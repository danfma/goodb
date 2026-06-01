using System.Linq;
using Dormant.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Dormant.Migrations.Tests;

/// <summary>SchemaDiffer: additive ops, flagged drops, unsupported alters, no-change.</summary>
public sealed class DifferTests
{
    [Test]
    public async Task No_change_yields_empty_diff()
    {
        var diff = SchemaDiffer.Diff(Fixtures.TodoV1(), Fixtures.TodoV1());
        await Assert.That(diff.IsEmpty).IsTrue();
        await Assert.That(diff.IsDestructive).IsFalse();
    }

    [Test]
    public async Task Added_column_and_table_are_additive()
    {
        var diff = SchemaDiffer.Diff(Fixtures.TodoV1(), Fixtures.TodoV2());

        await Assert.That(diff.IsDestructive).IsFalse();
        await Assert
            .That(diff.Operations.OfType<AddColumnOperation>().Any(o => o.Column.Name == "done"))
            .IsTrue();
        // A new table carries its constraints inside its CreateTableOperation (not a separate AddConstraint).
        var created = diff
            .Operations.OfType<CreateTableOperation>()
            .Single(o => o.Table.Name == "todo_list");
        await Assert
            .That(created.Table.Constraints.Any(c => c.Name == "todo_list_name_key"))
            .IsTrue();
    }

    [Test]
    public async Task Dropped_column_is_flagged_destructive()
    {
        var diff = SchemaDiffer.Diff(Fixtures.TodoV2(), Fixtures.TodoV1()); // reverse: drops done + todo_list
        await Assert.That(diff.IsDestructive).IsTrue();
        await Assert
            .That(diff.Operations.OfType<DropColumnOperation>().Any(o => o.Column == "done"))
            .IsTrue();
        await Assert
            .That(diff.Operations.OfType<DropTableOperation>().Any(o => o.Name == "todo_list"))
            .IsTrue();
    }

    [Test]
    public async Task Column_type_change_is_reported_unsupported()
    {
        var before = Fixtures.Snapshot(
            Fixtures.Table(
                "app",
                "t",
                new[] { Fixtures.Col("id", "Uuid", pk: true), Fixtures.Col("n", "Int") }
            )
        );
        var after = Fixtures.Snapshot(
            Fixtures.Table(
                "app",
                "t",
                new[] { Fixtures.Col("id", "Uuid", pk: true), Fixtures.Col("n", "Long") }
            )
        );

        var diff = SchemaDiffer.Diff(before, after);
        await Assert.That(diff.Operations.Count).IsEqualTo(0);
        await Assert.That(diff.Unsupported.Count).IsEqualTo(1);
    }
}
