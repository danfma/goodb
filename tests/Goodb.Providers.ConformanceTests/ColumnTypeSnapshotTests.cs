using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.MigrationDdl;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What the two databases are told of a column that has a type in one of them (044).</summary>
public sealed class ColumnTypeSnapshotTests
{
    [Test]
    [Arguments(DialectId.PostgreSql, "0f000000-0000-4000-8000-00000000000f")]
    [Arguments(DialectId.Sqlite, "0F000000-0000-4000-8000-00000000000F")]
    public async Task A_default_of_a_uuid_is_written_as_the_database_keeps_it(
        DialectId dialect,
        string kept
    )
    {
        var table = SchemaSnapshotRegistry.Current!.Tables.Single(x => x.Name == "column_accounts");

        var sql = MigrationDdlRenderers.For(dialect).Render(new CreateTableOperation(table))!;

        await Assert.That(sql).Contains($"DEFAULT '{kept}'");
    }
}
