using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A status only reads, so it does not wait for whoever is changing the schema.</summary>
public sealed class StatusDuringApplyTests
{
    [Test]
    public async Task A_status_answers_while_the_schema_lock_is_held()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Members("id"));
        await database.ApplyAsync();
        database.Capture(Members("id", "code"));

        await using var dataSource = GoodbPostgres.CreateDataSource(database.ConnectionString);
        await using var holder = await dataSource.OpenAsync();
        await holder.BeginAsync();
        await holder.LockSchemaAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var status = await MigrationRunner.StatusAsync(
            dataSource,
            database.MigrationsDirectory,
            Members("id", "code"),
            timeout.Token
        );

        await Assert.That(status.State).IsEqualTo(MigrationState.Pending);
        await Assert.That(status.Applied).IsEquivalentTo(["0001"]);
        await Assert.That(status.Pending).IsEquivalentTo(["0002"]);
    }

    // The history of another schema of the search path is not the one of this database's migrations.
    [Test]
    public async Task A_status_does_not_take_the_history_of_a_later_schema_of_the_search_path()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Members("id"));
        await database.ApplyAsync();

        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE SCHEMA tenant";
            await command.ExecuteNonQueryAsync();
        }

        await using var dataSource = GoodbPostgres.CreateDataSource(
            database.ConnectionString + ";Search Path=tenant,public"
        );

        var status = await MigrationRunner.StatusAsync(
            dataSource,
            database.MigrationsDirectory,
            Members("id")
        );

        await Assert.That(status.State).IsEqualTo(MigrationState.Pending);
        await Assert.That(status.Applied).IsEmpty();
    }

    private static SchemaSnapshot Members(params string[] columns) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "member",
                    [.. columns.Select(x => new ColumnSnapshot(x, "Int", false, false, null))],
                    []
                ),
            ]
        );
}
