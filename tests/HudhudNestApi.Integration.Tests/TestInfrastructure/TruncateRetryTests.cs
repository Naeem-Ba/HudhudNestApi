using HudhudNestApi.Integration.Tests.TestInfrastructure;
using Npgsql;
using Xunit;

namespace HudhudNestApi.Integration.Tests.TestInfrastructure;

public sealed class TruncateRetryTests
{
    private static PostgresException Failure(string sqlState)
        => new("error", "ERROR", "ERROR", sqlState);

    private static Task NoDelay(TimeSpan _, CancellationToken __) => Task.CompletedTask;

    [Fact]
    public async Task ADeadlockVictim_IsRetriedUntilItSucceeds()
    {
        var calls = 0;

        await TruncateRetry.RunAsync(() =>
        {
            calls++;
            return calls < 3 ? Task.FromException(Failure(PostgresErrorCodes.DeadlockDetected)) : Task.CompletedTask;
        }, delay: NoDelay);

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task ADeadlockThatNeverClears_StillFailsAfterTheLastAttempt()
    {
        var calls = 0;

        var ex = await Assert.ThrowsAsync<PostgresException>(() => TruncateRetry.RunAsync(() =>
        {
            calls++;
            return Task.FromException(Failure(PostgresErrorCodes.DeadlockDetected));
        }, delay: NoDelay));

        Assert.Equal(PostgresErrorCodes.DeadlockDetected, ex.SqlState);
        Assert.Equal(TruncateRetry.MaxAttempts, calls);
    }

    [Fact]
    public async Task AnyOtherDatabaseError_IsNotRetried()
    {
        var calls = 0;

        await Assert.ThrowsAsync<PostgresException>(() => TruncateRetry.RunAsync(() =>
        {
            calls++;
            return Task.FromException(Failure(PostgresErrorCodes.UndefinedTable));
        }, delay: NoDelay));

        Assert.Equal(1, calls);
    }
}
