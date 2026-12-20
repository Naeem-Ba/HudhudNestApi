using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Concurrency audit 2026-12-20, scope C: a CONTROLLED LOCAL LOAD STUDY, not a production load test. One machine (4 cores),
/// the API in-process (TestServer), one PostgreSQL 17 container, synthetic accounts. Runs only when HN_BENCH=1 is set
/// (otherwise the single test returns at once), so it never slows the normal suite. Every number comes from this run.
/// Measured per scenario and concurrency level: end-to-end latency (P50/P95/P99/max), status histogram, PostgreSQL
/// sessions by state (sampled every ~40 ms from pg_stat_activity), sessions waiting on a lock, Npgsql pool gauges
/// (connections in use / idle / pending requests, from the built-in "Npgsql" meter), deadlock counter, CPU time of the
/// process and its working set.
/// </summary>
[Collection("AuthPostgres")]
public sealed class ConcurrencyLoadBenchPostgresTests : IAsyncLifetime
{
    private const string Password = "StrongPass!123";
    private static readonly int[] Levels = { 1, 5, 10, 25, 50 };

    private PostgresAuthTestFactory _database = null!;
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION_STRING")
        ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
        ?? throw new InvalidOperationException("A PostgreSQL test connection string is required.");

    private static bool Enabled => Environment.GetEnvironmentVariable("HN_BENCH") == "1";

    public async Task InitializeAsync()
    {
        if (!Enabled) return;
        _database = new PostgresAuthTestFactory();
        await _database.PrepareDatabaseAsync();
    }

    public Task DisposeAsync()
    {
        _database?.Dispose();
        return Task.CompletedTask;
    }

    private sealed record Acct(string Email, Guid UserId)
    {
        public string Pw = Password;
        public string Access = "";
        public string Refresh = "";
    }

    private sealed class Host : IDisposable
    {
        public required Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> App;
        public required HttpClient Client;
        public void Dispose()
        {
            Client.Dispose();
            App.Dispose();
        }
    }

    private Host MakeHost(int? maxPool)
    {
        var app = _database.WithWebHostBuilder(b =>
        {
            TestIpHost.Configure(b);
            b.ConfigureAppConfiguration((_, c) =>
            {
                var settings = new Dictionary<string, string?> { ["Jwt:MaxActiveSessions"] = "5", ["Jwt:RefreshReuseGraceSeconds"] = "60" };
                var cs = new NpgsqlConnectionStringBuilder(ConnectionString) { ApplicationName = "hn-bench" };
                if (maxPool is not null) cs.MaxPoolSize = maxPool.Value;
                settings["ConnectionStrings:DefaultConnection"] = cs.ConnectionString;
                c.AddInMemoryCollection(settings);
            });
        });
        return new Host { App = app, Client = app.CreateClient(new() { HandleCookies = false }) };
    }

    private sealed record Sample(HttpStatusCode Status, double Ms, string? Code);

    private static async Task<(Sample Sample, string? Access, string? Refresh)> SendAsync(HttpClient client, string path, object body, string? bearer = null)
    {
        var sw = Stopwatch.StartNew();
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("X-Test-Ip", TestIpHost.NextIp());
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        sw.Stop();
        string? access = null, refresh = null, code = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("accessToken", out var a)) access = a.GetString();
                foreach (var n in new[] { "code", "errorCode" })
                    if (doc.RootElement.TryGetProperty(n, out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
            }
        }
        catch (JsonException)
        {
            // no JSON body
        }

        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            var c = cookies.FirstOrDefault(x => x.StartsWith("refresh_token=", StringComparison.Ordinal));
            if (c is not null) refresh = Uri.UnescapeDataString(c.Split(';')[0]["refresh_token=".Length..]);
        }

        return (new Sample(response.StatusCode, sw.Elapsed.TotalMilliseconds, code), access, refresh);
    }

    private async Task<List<Acct>> SeedAsync(Host host, int count)
    {
        var list = new List<Acct>();
        for (var i = 0; i < count; i++)
        {
            var email = $"bn{Guid.NewGuid():N}@test.local";
            var snapshot = await _database.SeedUserAsync(email);
            var a = new Acct(email, snapshot.IdentityId);
            var (s, access, refresh) = await SendAsync(host.Client, "/api/auth/login", new { email, password = Password });
            Assert.Equal(HttpStatusCode.OK, s.Status);
            a.Access = access!;
            a.Refresh = refresh!;
            list.Add(a);
        }

        return list;
    }

    // ───────────────────────────── instrumentation ─────────────────────────────

    private sealed class Probe : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private readonly MeterListener _listener = new();
        private readonly object _sync = new();
        public int MaxActive, MaxIdle, MaxIdleInTx, MaxLockWaiting, MaxTotal;
        public double MaxPoolUsed, MaxPoolIdle, MaxPoolPending;
        public readonly List<double> PoolWaitMs = new();
        public readonly List<double> UseTimeMs = new();
        private readonly long _deadlocksBefore;
        private readonly TimeSpan _cpuBefore;
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public Probe()
        {
            _deadlocksBefore = ConcurrencyAudit.ScalarAsync(ConnectionString, "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()").GetAwaiter().GetResult();
            _cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "Npgsql") listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<int>(OnLong);
            _listener.SetMeasurementEventCallback<long>((i, v, t, s) => OnLong(i, (int)v, t, s));
            _listener.SetMeasurementEventCallback<double>(OnDouble);
            _listener.Start();
            _loop = Task.Run(Loop);
        }

        private void OnLong(Instrument instrument, int value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        {
            lock (_sync)
            {
                if (instrument.Name == "db.client.connection.pending_requests") MaxPoolPending = Math.Max(MaxPoolPending, value);
                if (instrument.Name == "db.client.connection.count")
                {
                    foreach (var t in tags)
                    {
                        if (t.Key != "db.client.connection.state") continue;
                        if ((string?)t.Value == "used") MaxPoolUsed = Math.Max(MaxPoolUsed, value);
                        if ((string?)t.Value == "idle") MaxPoolIdle = Math.Max(MaxPoolIdle, value);
                    }
                }
            }
        }

        private void OnDouble(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        {
            lock (_sync)
            {
                if (instrument.Name == "db.client.connection.wait_time") PoolWaitMs.Add(value * 1000);
                if (instrument.Name == "db.client.connection.use_time") UseTimeMs.Add(value * 1000);
            }
        }

        private async Task Loop()
        {
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false, ApplicationName = "hn-probe" }.ConnectionString);
            await connection.OpenAsync();
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    _listener.RecordObservableInstruments();
                    await using var command = new NpgsqlCommand(
                        """
                        SELECT count(*) FILTER (WHERE state = 'active'),
                               count(*) FILTER (WHERE state = 'idle'),
                               count(*) FILTER (WHERE state = 'idle in transaction'),
                               count(*) FILTER (WHERE wait_event_type = 'Lock'),
                               count(*)
                        FROM pg_stat_activity
                        WHERE datname = current_database() AND application_name = 'hn-bench' AND pid <> pg_backend_pid()
                        """, connection);
                    await using var reader = await command.ExecuteReaderAsync(_stop.Token);
                    if (await reader.ReadAsync(_stop.Token))
                    {
                        lock (_sync)
                        {
                            MaxActive = Math.Max(MaxActive, (int)reader.GetInt64(0));
                            MaxIdle = Math.Max(MaxIdle, (int)reader.GetInt64(1));
                            MaxIdleInTx = Math.Max(MaxIdleInTx, (int)reader.GetInt64(2));
                            MaxLockWaiting = Math.Max(MaxLockWaiting, (int)reader.GetInt64(3));
                            MaxTotal = Math.Max(MaxTotal, (int)reader.GetInt64(4));
                        }
                    }

                    await Task.Delay(40, _stop.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        public string Finish()
        {
            _stop.Cancel();
            try { _loop.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            _listener.Dispose();
            var deadlocks = ConcurrencyAudit.ScalarAsync(ConnectionString, "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()").GetAwaiter().GetResult() - _deadlocksBefore;
            var cpu = (Process.GetCurrentProcess().TotalProcessorTime - _cpuBefore).TotalMilliseconds;
            var wall = _clock.Elapsed.TotalMilliseconds;
            var wait = PoolWaitMs.Count == 0 ? "n/a" : $"p95={Pct(PoolWaitMs, 95):F0}ms max={PoolWaitMs.Max():F0}ms";
            return $"pg(max active={MaxActive} idle={MaxIdle} idle-in-tx={MaxIdleInTx} lock-waiting={MaxLockWaiting} total={MaxTotal}) pool(max used={MaxPoolUsed} idle={MaxPoolIdle} pending={MaxPoolPending}; wait {wait}) deadlocks+{deadlocks} cpu={cpu:F0}ms/wall={wall:F0}ms rss={Process.GetCurrentProcess().WorkingSet64 / 1024 / 1024}MB";
        }

        public void Dispose() => _stop.Dispose();
    }

    private static double Pct(List<double> values, double p)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var rank = (int)Math.Ceiling(p / 100.0 * sorted.Count) - 1;
        return sorted[Math.Clamp(rank, 0, sorted.Count - 1)];
    }

    private static void Report(string scenario, int n, List<Sample> samples, string probe, string? note = null)
    {
        var statuses = string.Join(",", samples.GroupBy(s => $"{(int)s.Status}{(s.Code is null ? "" : "/" + s.Code)}").OrderBy(g => g.Key).Select(g => $"{g.Key}x{g.Count()}"));
        var ms = samples.Select(s => s.Ms).ToList();
        var enough = samples.Count >= 100;
        var line = $"BENCH {scenario} N={n} samples={samples.Count} P50={Pct(ms, 50):F0}ms P95={(enough ? $"{Pct(ms, 95):F0}ms" : $"({Pct(ms, 95):F0}ms, n<100)")} P99={(enough ? $"{Pct(ms, 99):F0}ms" : "n/a (n<100)")} max={ms.Max():F0}ms status[{statuses}] {probe}{(note is null ? "" : " " + note)}";
        ConcurrencyAudit.Write(line);
    }

    private static async Task<List<Sample>> BurstAsync(IEnumerable<Func<Task<Sample>>> work)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = work.Select(w => Task.Run(async () => { await gate.Task; return await w(); })).ToList();
        await Task.Delay(50);
        gate.SetResult();
        return (await Task.WhenAll(tasks)).ToList();
    }

    // ───────────────────────────── the study ─────────────────────────────

    [Fact(DisplayName = "BENCH (HN_BENCH=1 only): controlled local load study of the session lock path at 1/5/10/25/50 concurrent requests, default pool and a 20-connection pool")]
    public async Task Bench()
    {
        if (!Enabled) return;

        foreach (var pool in new int?[] { null, 20 })
        {
            using var host = MakeHost(pool);
            var tag = pool is null ? "pool=default(100)" : "pool=20";
            var users = await SeedAsync(host, 50);

            // S1: N DIFFERENT users refresh at once (the common case: no two requests share a lock)
            foreach (var n in Levels)
            {
                using var probe = new Probe();
                var all = new List<Sample>();
                var rounds = Math.Max(2, 120 / n);
                for (var r = 0; r < rounds; r++)
                {
                    var batch = users.Take(n).ToList();
                    var results = await BurstAsync(batch.Select(u => (Func<Task<Sample>>)(async () =>
                    {
                        var (s, access, refresh) = await SendAsync(host.Client, "/api/auth/refresh", new { RefreshToken = u.Refresh });
                        if (s.Status == HttpStatusCode.OK) { u.Access = access!; u.Refresh = refresh!; }
                        return s;
                    })));
                    all.AddRange(results);
                }

                Report($"S1 refresh, N different users [{tag}]", n, all, probe.Finish());
            }

            // S2: N concurrent sign-ins of ONE user (they queue on that user's lock, each holding a pooled connection while it waits)
            foreach (var n in Levels)
            {
                var victim = users[40];
                using var probe = new Probe();
                var all = new List<Sample>();
                for (var r = 0; r < 3; r++)
                    all.AddRange(await BurstAsync(Enumerable.Range(0, n).Select(_ => (Func<Task<Sample>>)(async () =>
                        (await SendAsync(host.Client, "/api/auth/login", new { email = victim.Email, password = Password })).Sample))));
                Report($"S2 sign-in, N concurrent of ONE user [{tag}]", n, all, probe.Finish());
            }

            // S3: N DIFFERENT users change their password at once (the transaction stays open while the new password is hashed)
            var changeUses = users.ToDictionary(u => u.UserId, _ => 0);
            foreach (var n in Levels)
            {
                // refresh the access tokens first so every change carries a valid token
                foreach (var u in users.Take(n))
                {
                    var (s, access, refresh) = await SendAsync(host.Client, "/api/auth/login", new { email = u.Email, password = u.Pw });
                    Assert.Equal(HttpStatusCode.OK, s.Status);
                    u.Access = access!;
                    u.Refresh = refresh!;
                }

                using var probe = new Probe();
                var results = await BurstAsync(users.Take(n).Select(u => (Func<Task<Sample>>)(async () =>
                {
                    var next = $"Bn-{Guid.NewGuid():N}!Aa1";
                    var (s, _, _) = await SendAsync(host.Client, "/api/users/me/change-password", new { currentPassword = u.Pw, newPassword = next }, u.Access);
                    if (s.Status == HttpStatusCode.NoContent) u.Pw = next;
                    return s;
                })));
                Report($"S3 change-password, N different users [{tag}]", n, results, probe.Finish());
                foreach (var u in users.Take(n)) changeUses[u.UserId]++;
            }
        }

        // S4: noisy neighbour on a 20-connection pool: 50 concurrent password changes by 50 users while OTHER users refresh
        using (var host = MakeHost(20))
        {
            var users = await SeedAsync(host, 60);
            var quiet = users.Skip(50).ToList();

            async Task<List<Sample>> QuietRefreshesAsync(int count)
            {
                var list = new List<Sample>();
                for (var i = 0; i < count; i++)
                {
                    var q = quiet[i % quiet.Count];
                    var (s, access, refresh) = await SendAsync(host.Client, "/api/auth/refresh", new { RefreshToken = q.Refresh });
                    if (s.Status == HttpStatusCode.OK) { q.Access = access!; q.Refresh = refresh!; }
                    list.Add(s);
                }

                return list;
            }

            var baseline = await QuietRefreshesAsync(40);
            Report("S4 neighbour refresh, NO load [pool=20]", 1, baseline, "(baseline)");

            using var probe = new Probe();
            var storm = BurstAsync(users.Take(50).Select(u => (Func<Task<Sample>>)(async () =>
            {
                var next = $"Bn-{Guid.NewGuid():N}!Aa1";
                var (s, _, _) = await SendAsync(host.Client, "/api/users/me/change-password", new { currentPassword = u.Pw, newPassword = next }, u.Access);
                return s;
            })));
            await Task.Delay(100);
            var during = new List<Sample>();
            while (!storm.IsCompleted) during.AddRange(await QuietRefreshesAsync(5));
            var stormResults = await storm;
            Report("S4 neighbour refresh WHILE 50 users change passwords [pool=20]", 1, during, probe.Finish(), $"(storm statuses: {string.Join(",", stormResults.GroupBy(s => $"{(int)s.Status}").Select(g => $"{g.Key}x{g.Count()}"))}; storm P50={Pct(stormResults.Select(s => s.Ms).ToList(), 50):F0}ms max={stormResults.Max(s => s.Ms):F0}ms)");
        }
    }
}
