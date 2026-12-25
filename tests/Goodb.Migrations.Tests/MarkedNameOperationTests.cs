using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Every operation over a table whose name came from <c>db("…")</c> says so.</summary>
public sealed class MarkedNameOperationTests
{
    [Test]
    public async Task Constraints_columns_and_tables_are_changed_under_the_marked_name()
    {
        // Two keys exchange their names, so that one of them steps aside first.
        var before = Fixtures.Snapshot(
            Marked(
                "Members",
                ["id", "old"],
                Constraint(ConstraintSnapshotKind.PrimaryKey, "first", "id"),
                Constraint(ConstraintSnapshotKind.Unique, "gone", "old")
            ),
            Marked(
                "Cards",
                ["id"],
                Constraint(ConstraintSnapshotKind.PrimaryKey, "second", "id")
            ),
            Marked("Dropped", ["id"])
        );

        var after = Fixtures.Snapshot(
            Marked(
                "Members",
                ["id", "new"],
                Constraint(ConstraintSnapshotKind.PrimaryKey, "second", "id"),
                Constraint(ConstraintSnapshotKind.Unique, "added", "new")
            ),
            Marked("Cards", ["id"], Constraint(ConstraintSnapshotKind.PrimaryKey, "first", "id"))
        );

        var operations = SchemaDiffer.Diff(before, after).Operations;

        await Assert
            .That(operations.Select(x => x.GetType().Name).Distinct())
            .IsEquivalentTo([
                nameof(DropConstraintOperation),
                nameof(DropTableOperation),
                nameof(RenameConstraintOperation),
                nameof(AddColumnOperation),
                nameof(DropColumnOperation),
                nameof(AddConstraintOperation),
            ]);

        await Assert.That(operations.Where(x => !IsMarked(x))).IsEmpty();
    }

    private static bool IsMarked(MigrationOperation operation) =>
        operation switch
        {
            DropConstraintOperation x => x.IsNameExplicit,
            DropTableOperation x => x.IsNameExplicit,
            RenameConstraintOperation x => x.IsNameExplicit,
            AddColumnOperation x => x.IsNameExplicit,
            DropColumnOperation x => x.IsNameExplicit,
            AddConstraintOperation x => x.IsNameExplicit,
            _ => false,
        };

    private static TableSnapshot Marked(
        string name,
        string[] columns,
        params ConstraintSnapshot[] constraints
    ) =>
        Fixtures.Table(
            "shop",
            name,
            [.. columns.Select(x => Fixtures.Col(x, "Int"))],
            constraints
        ) with
        {
            IsNameExplicit = true,
        };

    private static ConstraintSnapshot Constraint(
        ConstraintSnapshotKind kind,
        string name,
        string column
    ) => new(kind, name, [column], null);
}
