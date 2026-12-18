using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HudhudNestApi.Integration.Tests.TestInfrastructure;

/// <summary>
/// Runs a fixture's <c>TRUNCATE ... CASCADE</c> and retries it when PostgreSQL picks it as the victim of a deadlock.
/// </summary>
/// <remarks>
/// A test class's host starts every background service as soon as the fixture touches <c>Services</c>, and several of
/// them sweep tables at start-up while the fixture empties the same database. TRUNCATE takes ACCESS EXCLUSIVE locks on
/// its tables one after another, a sweep takes row locks in its own order, and when the two meet PostgreSQL aborts one
/// with 40P01 (seen in CI on <c>InvestmentApiTestFactory</c> three times on 2026-12-17/18, each time in a different
/// test class). PostgreSQL's documentation says a deadlock victim is to be retried. Only 40P01 is retried, a bounded
/// number of times; any other error, and a deadlock that does not clear, still fails the fixture.
/// </remarks>
internal static class TruncateRetry
{
    internal const int MaxAttempts = 5;

    internal static Task ExecuteAsync(DbContext db, string sql, CancellationToken cancellationToken = default)
        => RunAsync(() => db.Database.ExecuteSqlRawAsync(sql, cancellationToken), cancellationToken: cancellationToken);

    internal static async Task RunAsync(
        Func<Task> action,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        CancellationToken cancellationToken = default)
    {
        delay ??= Task.Delay;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action();
                return;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DeadlockDetected && attempt < MaxAttempts)
            {
                await delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken);
            }
        }
    }
}
