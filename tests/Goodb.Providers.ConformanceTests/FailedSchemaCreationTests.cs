using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Core.Migrations;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A schema creation that fails over a session of the caller leaves nothing it began in that session.</summary>
public sealed class FailedSchemaCreationTests
{
    [Test]
    public async Task Postgres_rolls_back_and_leaves_the_session_usable()
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync("postgres");

        // An enum takes the name of a table, which IF NOT EXISTS does not look at.
        await harness.ExecuteAsync("CREATE TYPE public.jotting AS ENUM ('a')");
        await using var dataSource = GoodbPostgres.CreateDataSource(harness.ConnectionString);
        await using var session = await dataSource.OpenAsync();

        await Assert
            .That(async () => await SchemaInitializer.EnsureCreatedAsync(session))
            .Throws<DbException>();

        // No lock is left while the session of the caller is still open.
        await Assert
            .That(
                await harness.RowsAsync(
                    "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' "
                        + "AND database = (SELECT oid FROM pg_database WHERE datname = current_database())"
                )
            )
            .IsEquivalentTo(["0"]);

        // And the session takes another transaction.
        await session.BeginAsync();
        await session.RollbackAsync();
    }

    [Test]
    public async Task Sqlite_rolls_back_and_lets_the_write_lock_go()
    {
        var file = Path.Combine(Path.GetTempPath(), $"goodb_{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={file};Pooling=False";

        try
        {
            await using var other = new SqliteConnection(connectionString);
            await other.OpenAsync();

            // An index takes the name of a table.
            await using var command = other.CreateCommand();

            command.CommandText =
                "CREATE TABLE other (x integer); CREATE INDEX \"public.jotting\" ON other (x)";

            await command.ExecuteNonQueryAsync();

            await using var dataSource = GoodbSqlite.CreateDataSource(connectionString);
            await using var session = await dataSource.OpenAsync();

            await Assert
                .That(async () => await SchemaInitializer.EnsureCreatedAsync(session))
                .Throws<DbException>();

            // Another connection writes while the session of the caller is still open.
            command.CommandTimeout = 1;
            command.CommandText = "INSERT INTO other VALUES (1)";
            await command.ExecuteNonQueryAsync();

            await session.BeginAsync();
            await session.RollbackAsync();
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_transaction_of_the_caller_is_not_ended(string provider)
    {
        await using var harness = await ProviderHarness.CreateEmptyAsync(provider);
        await harness.ExecuteAsync("CREATE TABLE notes (x integer)");

        await using var dataSource =
            provider == "postgres"
                ? GoodbPostgres.CreateDataSource(harness.ConnectionString)
                : GoodbSqlite.CreateDataSource(harness.ConnectionString);

        await using var session = await dataSource.OpenAsync();
        await session.BeginAsync();
        await session.ExecuteAsync(new AdmittedStatement(new("INSERT INTO notes VALUES (1)")));

        await Assert
            .That(async () => await SchemaInitializer.EnsureCreatedAsync(session))
            .Throws<InvalidOperationException>();

        await session.CommitAsync();

        await Assert
            .That(await harness.RowsAsync("SELECT count(*) FROM notes"))
            .IsEquivalentTo(["1"]);
    }
}
