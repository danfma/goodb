using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 029: the generator and the migrations each write the DDL of <c>@generated</c> and <c>@default</c>, from code
/// that cannot be shared. Every type a default may have is in the module <c>defaults</c>, and every shape of a key that
/// the database fills in <c>numbering</c>.
/// </summary>
public sealed class FilledColumnDdlParityTests
{
    [Test]
    [Arguments(DialectId.PostgreSql, "defaults")]
    [Arguments(DialectId.Sqlite, "defaults")]
    [Arguments(DialectId.PostgreSql, "numbering")]
    [Arguments(DialectId.Sqlite, "numbering")]
    public async Task Schema_creation_and_migrations_create_one_table(
        DialectId dialect,
        string schema
    )
    {
        var renderer = MigrationDdlRenderers.For(dialect);

        var migrated = SchemaSnapshotRegistry
            .Current!.Tables.Where(x => x.Schema == schema)
            .Select(x => renderer.Render(new CreateTableOperation(x))!)
            .ToList();

        var created = EntityBindings
            .All()
            .Where(x => x.Schema == schema)
            .Select(x => x.CreateTableSql(dialect))
            .ToList();

        await Assert.That(created).IsNotEmpty();
        await Assert.That(migrated).IsEquivalentTo(created);
    }

    [Test]
    [Arguments(DialectId.PostgreSql, "DEFAULT ", "GENERATED ALWAYS AS IDENTITY")]
    [Arguments(DialectId.Sqlite, "DEFAULT ", "AUTOINCREMENT")]
    public async Task The_tables_compared_hold_both(
        DialectId dialect,
        string defaulted,
        string generated
    )
    {
        var statements = string.Join(
            '\n',
            EntityBindings
                .All()
                .Where(x => x.Schema is "defaults" or "numbering")
                .Select(x => x.CreateTableSql(dialect))
        );

        await Assert.That(statements).Contains(defaulted);
        await Assert.That(statements).Contains(generated);
    }
}
