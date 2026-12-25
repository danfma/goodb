using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Testing.PostgreSql;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Instances of an application that start together change the schema of one database at a time.</summary>
public sealed class ConcurrentSchemaConformanceTests
{
    private const int Instances = 8;

    // Each round starts from an empty database, as the race is lost only some of the time.
    private const int Rounds = 5;

    // Given to every statement of the connection, so it has to be enough for them on a loaded machine.
    private const int CommandTimeoutSeconds = 5;

    private static readonly string[] EachOnce = ["0001", "0002"];

    [Test]
    public async Task Postgres_is_created_by_processes_that_start_together()
    {
        for (var round = 0; round < Rounds; round++)
        {
            await using var database = await PostgresDatabase.CreateAsync();

            await Together(async () =>
                await GoodbPostgres.EnsureCreatedAsync(database.ConnectionString)
            );
        }
    }

    [Test]
    public async Task Sqlite_is_created_by_connections_that_start_together()
    {
        for (var round = 0; round < Rounds * 4; round++)
        {
            var file = Path.Combine(Path.GetTempPath(), $"goodb_{Guid.NewGuid():N}.db");
            var connectionString = $"Data Source={file};Pooling=False";

            try
            {
                await Together(async () => await GoodbSqlite.EnsureCreatedAsync(connectionString));
            }
            finally
            {
                File.Delete(file);
            }
        }
    }

    // Another instance may take longer to change the schema than any one statement is given.
    [Test]
    public async Task Postgres_waits_for_the_schema_lock_past_the_command_timeout()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        var connectionString = database.ConnectionString;

        await using var dataSource = GoodbPostgres.CreateDataSource(connectionString);
        await using var holder = await dataSource.OpenAsync();
        await holder.BeginAsync();
        await holder.LockSchemaAsync();

        var creation = Task.Run(async () =>
            await GoodbPostgres.EnsureCreatedAsync(
                $"{connectionString};Command Timeout={CommandTimeoutSeconds}"
            )
        );

        await WaitsForTheLockLongerThan(
            connectionString,
            TimeSpan.FromSeconds(CommandTimeoutSeconds + 2),
            creation
        );

        await holder.CommitAsync();
        await creation;
    }

    // The first test passes by luck of timing too, so this one holds the write lock while the schema is created.
    [Test]
    public async Task Sqlite_schema_creation_waits_for_the_connection_that_writes()
    {
        var file = Path.Combine(Path.GetTempPath(), $"goodb_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={file};Pooling=False";

        try
        {
            await using var writer = new SqliteConnection(connectionString);
            await writer.OpenAsync();
            var transaction = writer.BeginTransaction();

            var creation = Task.Run(async () =>
                await GoodbSqlite.EnsureCreatedAsync(connectionString)
            );

            await Task.Delay(TimeSpan.FromSeconds(1));
            await Assert.That(creation.IsCompleted).IsFalse();

            await transaction.CommitAsync();
            await creation;
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public async Task Migrations_applied_by_processes_that_start_together_run_once()
    {
        for (var round = 0; round < Rounds; round++)
        {
            await using var database = await MigratedDatabase.CreateAsync();
            var id = new ColumnSnapshot("id", "Int", true, true, null);
            database.Capture(Members(id));
            database.Capture(Members(id, new ColumnSnapshot("code", "Int", false, false, null)));
            var applied = new System.Collections.Concurrent.ConcurrentBag<string>();

            await Together(async () =>
            {
                var result = await database.ApplyAsync();
                await Assert.That(result.Refusal).IsNull();

                foreach (var done in result.Applied)
                {
                    applied.Add(done);
                }
            });

            await Assert.That(applied).IsEquivalentTo(EachOnce);
        }
    }

    // As the server sees it: a statement of this database that has asked for an advisory lock and not been given it.
    // A creation that ends instead of waiting fails the test with its own error.
    private static async Task WaitsForTheLockLongerThan(
        string connectionString,
        TimeSpan duration,
        Task creation
    )
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1
                FROM pg_stat_activity a
                JOIN pg_locks l ON l.pid = a.pid
                WHERE a.datname = current_database()
                  AND l.locktype = 'advisory'
                  AND NOT l.granted
                  AND clock_timestamp() - a.query_start > $1
            )
            """,
            connection
        );

        command.Parameters.Add(new NpgsqlParameter<TimeSpan> { TypedValue = duration });

        using var giveUp = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        while (!(bool)(await command.ExecuteScalarAsync(giveUp.Token))!)
        {
            if (creation.IsCompleted)
            {
                await creation;
                Assert.Fail("The schema was created while another connection held its lock.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), giveUp.Token);
        }
    }

    private static SchemaSnapshot Members(params ColumnSnapshot[] columns) =>
        new(1, ["app"], [new TableSnapshot("app", "member", columns, [])]);

    private static async Task Together(Func<Task> start)
    {
        using var ready = new SemaphoreSlim(0);

        var instances = Enumerable
            .Range(0, Instances)
            .Select(_ =>
                Task.Run(async () =>
                {
                    await ready.WaitAsync();
                    await start();
                })
            )
            .ToList();

        ready.Release(Instances);
        await Task.WhenAll(instances);
    }
}
