using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Npgsql;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Shared plumbing of the concurrency audit tests (2026-12-20): a start barrier that really starts the operations together
/// and proves they overlapped, a result record that carries the timestamps, and an append-only results file the audit
/// reads (HN_AUDIT_OUT; nothing is written when it is not set). Synthetic data only.
/// </summary>
internal sealed record OpResult(string Name, HttpStatusCode Status, string? RefreshToken, string? AccessToken, string Body, long StartTicks, long EndTicks)
{
    public double Millis => (EndTicks - StartTicks) * 1000.0 / Stopwatch.Frequency;

    public bool Succeeded => (int)Status is >= 200 and < 300;

    public string? ErrorCode
    {
        get
        {
            try
            {
                using var doc = JsonDocument.Parse(Body);
                foreach (var name in new[] { "errorCode", "code" })
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                        return value.GetString();
            }
            catch (JsonException)
            {
                // an answer without a JSON body has no code
            }

            return null;
        }
    }
}

internal static class ConcurrencyAudit
{
    /// <summary>
    /// Starts every operation at the same moment: each one parks at the gate after reporting that it is ready, the gate
    /// opens when all are ready. Returns the results in the order of the arguments, and whether the executions overlapped
    /// (every operation had started before any operation finished).
    /// </summary>
    public static async Task<(OpResult[] Results, bool Overlapped)> RaceAsync(params Func<Task<OpResult>>[] operations)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = operations.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var tasks = operations.Select((operation, index) => Task.Run(async () =>
        {
            ready[index].SetResult();
            await gate.Task;
            return await operation();
        })).ToArray();

        await Task.WhenAll(ready.Select(r => r.Task));
        gate.SetResult();
        var results = await Task.WhenAll(tasks);
        return (results, results.Max(r => r.StartTicks) < results.Min(r => r.EndTicks));
    }

    private static readonly object Sync = new();

    public static void Write(string line)
    {
        var path = Environment.GetEnvironmentVariable("HN_AUDIT_OUT");
        if (string.IsNullOrEmpty(path)) return;
        lock (Sync) File.AppendAllText(path, line + Environment.NewLine);
    }

    public static async Task<long> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    public static async Task ExecAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Waits (a condition, not a delay) until the count query returns at least <paramref name="atLeast"/>.</summary>
    public static async Task WaitUntilAsync(string connectionString, string countSql, int atLeast = 1, double seconds = 2.5)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await ScalarAsync(connectionString, countSql) >= atLeast) return;
            await Task.Yield();
        }

        throw new TimeoutException($"the awaited database condition never became true: {countSql}");
    }
}

/// <summary>
/// The per-address rate limiters are a separate control with their own tests; the concurrency scenarios send many requests
/// from one test client, so the test host takes the caller address from an X-Test-Ip header (one bucket per request).
/// </summary>
internal static class TestIpHost
{
    private static int _counter = 5000;

    public static string NextIp()
    {
        var n = Interlocked.Increment(ref _counter);
        return $"10.{(n >> 16) & 255}.{(n >> 8) & 255}.{n & 255}";
    }

    public static void Configure(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
        builder.ConfigureServices(services =>
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddTransient<Microsoft.AspNetCore.Hosting.IStartupFilter, Filter>(services));

    private sealed class Filter : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            Microsoft.AspNetCore.Builder.UseExtensions.Use(app, async (context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Ip", out var ip) && System.Net.IPAddress.TryParse(ip.ToString(), out var parsed))
                    context.Connection.RemoteIpAddress = parsed;
                await nextMiddleware();
            });
            next(app);
        };
    }
}
