using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>
/// The snapshot says the empty collection of values (037) as PostgreSQL reads it, which SQLite writes by the type of
/// the column.
/// </summary>
public sealed class ValueCollectionDefaultMigrationTests
{
    [Test]
    [Arguments(DialectId.PostgreSql, "Set<String>", "DEFAULT '{}'")]
    [Arguments(DialectId.PostgreSql, "Map<String, Int>", "DEFAULT '{}'")]
    [Arguments(DialectId.Sqlite, "Set<String>", "DEFAULT '[]'")]
    [Arguments(DialectId.Sqlite, "List<Int>", "DEFAULT '[]'")]
    [Arguments(DialectId.Sqlite, "Bag<Uuid>", "DEFAULT '[]'")]
    [Arguments(DialectId.Sqlite, "Map<String, Int>", "DEFAULT '{}'")]
    [Arguments(DialectId.Sqlite, "String", "DEFAULT '{}'")]
    public async Task The_empty_collection_is_the_default_of_its_column(
        DialectId dialect,
        string type,
        string expected
    )
    {
        var table = new TableSnapshot(
            "app",
            "product",
            [new ColumnSnapshot("values", type, true, false, "'{}'")],
            []
        );

        var statements = MigrationDdlRenderers
            .For(dialect)
            .RenderAll([new CreateTableOperation(table)]);

        await Assert.That(string.Join(";", statements.Select(x => x.Sql))).Contains(expected);
    }
}
