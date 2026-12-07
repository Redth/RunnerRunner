using Npgsql;

namespace RunnerRunner.Server.Data;

public static class OrleansSchemaInitializer
{
    private const long AdvisoryLockId = 0x52756E6E657201L;

    private static readonly SchemaScript[] Scripts =
    [
        new("orleansquery", "00-PostgreSQL-Main.sql"),
        new("orleansmembershiptable", "01-PostgreSQL-Clustering.sql"),
        new("orleansstorage", "02-PostgreSQL-Persistence.sql"),
        new("orleansreminderstable", "03-PostgreSQL-Reminders.sql"),
    ];

    private static readonly QueryMigration[] QueryMigrations =
    [
        new("CleanupDefunctSiloEntriesKey", "04-PostgreSQL-Clustering-Orleans10.sql"),
    ];

    public static async Task EnsureCreatedAsync(
        string connectionString,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var scriptDirectory = Path.Combine(AppContext.BaseDirectory, "postgres-init");

        await using var connection = new NpgsqlConnection(connectionString);

        // After a host reboot Docker restarts every container at once (compose depends_on
        // is not honoured), so Postgres may still be starting up (57P03) or not listening yet.
        await RetryTransientAsync(
            connection.OpenAsync,
            logger,
            MaxOpenAttempts,
            OpenRetryDelay,
            cancellationToken);

        await ExecuteNonQueryAsync(
            connection,
            $"SELECT pg_advisory_lock({AdvisoryLockId});",
            cancellationToken);

        try
        {
            foreach (var script in Scripts)
            {
                if (await TableExistsAsync(connection, script.RequiredTable, cancellationToken))
                {
                    continue;
                }

                var scriptPath = Path.Combine(scriptDirectory, script.FileName);
                if (!File.Exists(scriptPath))
                {
                    throw new FileNotFoundException(
                        $"Required Orleans PostgreSQL schema script was not found: {scriptPath}",
                        scriptPath);
                }

                logger.LogInformation(
                    "Applying Orleans PostgreSQL schema script {ScriptFile}.",
                    script.FileName);

                var sql = await File.ReadAllTextAsync(scriptPath, cancellationToken);
                await ExecuteNonQueryAsync(connection, sql, cancellationToken);
            }

            foreach (var migration in QueryMigrations)
            {
                if (await QueryExistsAsync(connection, migration.QueryKey, cancellationToken))
                {
                    continue;
                }

                var scriptPath = Path.Combine(scriptDirectory, migration.FileName);
                if (!File.Exists(scriptPath))
                {
                    throw new FileNotFoundException(
                        $"Required Orleans PostgreSQL schema migration was not found: {scriptPath}",
                        scriptPath);
                }

                logger.LogInformation(
                    "Applying Orleans PostgreSQL schema migration {ScriptFile}.",
                    migration.FileName);

                var sql = await File.ReadAllTextAsync(scriptPath, cancellationToken);
                await ExecuteNonQueryAsync(connection, sql, cancellationToken);
            }
        }
        finally
        {
            await ExecuteNonQueryAsync(
                connection,
                $"SELECT pg_advisory_unlock({AdvisoryLockId});",
                CancellationToken.None);
        }
    }

    private const int MaxOpenAttempts = 30;
    private static readonly TimeSpan OpenRetryDelay = TimeSpan.FromSeconds(2);

    internal static async Task RetryTransientAsync(
        Func<CancellationToken, Task> action,
        ILogger logger,
        int maxAttempts,
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action(cancellationToken);
                return;
            }
            catch (NpgsqlException ex) when (ex.IsTransient && attempt < maxAttempts)
            {
                logger.LogWarning(
                    "PostgreSQL not ready (attempt {Attempt}/{MaxAttempts}): {Message}. Retrying in {Delay}.",
                    attempt,
                    maxAttempts,
                    ex.Message,
                    delay);
                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    private static async Task<bool> TableExistsAsync(
        NpgsqlConnection connection,
        string tableName,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT to_regclass(@table_name) IS NOT NULL;";
        command.Parameters.AddWithValue("table_name", $"public.{tableName}");
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is true;
    }

    private static async Task<bool> QueryExistsAsync(
        NpgsqlConnection connection,
        string queryKey,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM OrleansQuery WHERE QueryKey = @query_key);";
        command.Parameters.AddWithValue("query_key", queryKey);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is true;
    }

    private static async Task ExecuteNonQueryAsync(
        NpgsqlConnection connection,
        string commandText,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = commandText;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record SchemaScript(string RequiredTable, string FileName);

    private sealed record QueryMigration(string QueryKey, string FileName);
}
