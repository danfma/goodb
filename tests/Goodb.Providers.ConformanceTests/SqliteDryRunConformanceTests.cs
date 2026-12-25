using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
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
}
