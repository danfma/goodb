using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.MigrationDdl;
using Goodb.Providers.ConformanceTests.Schema.Widening;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What <c>dry-run</c> prints for SQLite runs on SQLite.</summary>
public sealed class SqliteDryRunConformanceTests
{
    // SQLite adds no PRIMARY KEY column to a table that exists, so it is reported as the other operations it lacks.
    [Test]
    public async Task A_key_column_added_to_a_table_is_not_written_for_SQLite()
    {
        var table = new TableSnapshot(
            "app",
            "member",
            [new ColumnSnapshot("name", "String", false, false, null)],
            []
        );

        var script = MigrationDdlRenderers
            .For(DialectId.Sqlite)
            .RenderAll([
                new CreateTableOperation(table),
                new AddColumnOperation(
                    "app",
                    "member",
                    new ColumnSnapshot("id", "Int", true, true, null)
                ),
            ]);

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        foreach (var statement in script.Where(x => x.Sql is not null))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement.Sql;
            await command.ExecuteNonQueryAsync();
        }

        await Assert.That(script[^1].Sql).IsNull();
    }

    // A computed whole number is converted in a way that only the text written for SQLite says.
    [Test]
    public async Task A_check_over_a_computed_whole_number_holds_in_the_SQLite_script()
    {
        var all = SchemaSnapshotRegistry.Current!;
        var table = all.Tables.Single(x => x.Name == "price_above");

        var script = MigrationDdlRenderers
            .For(DialectId.Sqlite)
            .RenderAll([new CreateTableOperation(table)]);

        // The provider's functions and collation are registered on the connections it opens.
        await using var harness = await ProviderHarness.CreateEmptyAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();

        foreach (var statement in script.Where(x => x.Sql is not null))
        {
            await session.ExecuteWriteAsync(new PreparedStatement(statement.Sql!));
        }

        await session.AddPriceAbove(1, 0, 1m);

        await Assert
            .That(async () => await session.AddPriceAbove(2, 0, 0.9999999999999999999999m))
            .ThrowsException();
    }
}
