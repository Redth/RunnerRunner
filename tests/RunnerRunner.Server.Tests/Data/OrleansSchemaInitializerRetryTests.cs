using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using RunnerRunner.Server.Data;

namespace RunnerRunner.Server.Tests.Data;

public class OrleansSchemaInitializerRetryTests
{
    private static PostgresException StartingUp() =>
        new("the database system is starting up", "FATAL", "FATAL", PostgresErrorCodes.CannotConnectNow);

    [Fact]
    public async Task RetriesWhileDatabaseIsStartingUp()
    {
        var calls = 0;

        await OrleansSchemaInitializer.RetryTransientAsync(
            _ => ++calls < 3 ? throw StartingUp() : Task.CompletedTask,
            NullLogger.Instance,
            maxAttempts: 5,
            TimeSpan.Zero,
            CancellationToken.None);

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task GivesUpAfterMaxAttempts()
    {
        var calls = 0;

        await Assert.ThrowsAsync<PostgresException>(() => OrleansSchemaInitializer.RetryTransientAsync(
            _ => { calls++; throw StartingUp(); },
            NullLogger.Instance,
            maxAttempts: 4,
            TimeSpan.Zero,
            CancellationToken.None));

        Assert.Equal(4, calls);
    }

    [Fact]
    public async Task DoesNotRetryNonTransientErrors()
    {
        var calls = 0;

        await Assert.ThrowsAsync<PostgresException>(() => OrleansSchemaInitializer.RetryTransientAsync(
            _ =>
            {
                calls++;
                throw new PostgresException("password authentication failed", "FATAL", "FATAL", PostgresErrorCodes.InvalidPassword);
            },
            NullLogger.Instance,
            maxAttempts: 5,
            TimeSpan.Zero,
            CancellationToken.None));

        Assert.Equal(1, calls);
    }
}
