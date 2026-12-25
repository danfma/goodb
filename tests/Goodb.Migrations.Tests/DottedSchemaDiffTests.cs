using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Feature 027: a schema that <c>db("…")</c> names may hold a dot.</summary>
public sealed class DottedSchemaDiffTests
{
    [Test]
    public async Task Tables_whose_schema_and_name_read_alike_are_told_apart()
    {
        var before = Snapshot(Table("a.b", "c", "id"), Table("a", "b.c", "id"));
        var after = Snapshot(Table("a.b", "c", "id", "added"), Table("a", "b.c", "id"));

        var diff = SchemaDiffer.Diff(before, after);

        await Assert.That(diff.Operations.Count).IsEqualTo(1);

        var added = (AddColumnOperation)diff.Operations[0];

        await Assert.That(added.Schema).IsEqualTo("a.b");
        await Assert.That(added.Table).IsEqualTo("c");
    }

    [Test]
    public async Task Two_tables_that_read_alike_and_did_not_change_give_no_operation()
    {
        var snapshot = Snapshot(Table("a.b", "c", "id", "of_one"), Table("a", "b.c", "id"));

        var diff = SchemaDiffer.Diff(snapshot, snapshot);

        await Assert.That(diff.Operations.Count).IsEqualTo(0);
    }

    private static SchemaSnapshot Snapshot(params TableSnapshot[] tables) =>
        new(1, ["a", "a.b"], tables);

    private static TableSnapshot Table(string schema, string name, params string[] columns) =>
        new(
            schema,
            name,
            [.. columns.Select(x => new ColumnSnapshot(x, "Int", false, false, null))],
            []
        );
}
