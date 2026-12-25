using Goodb.Abstractions.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>How the constraints of a table evolve through migrations, on PostgreSQL.</summary>
public sealed class ConstraintMigrationConformanceTests
{
    private const string ColumnNames =
        "SELECT column_name FROM information_schema.columns WHERE table_name = 'member' ORDER BY 1";

    private static readonly ColumnSnapshot Id = new("id", "Int", true, true, null);
    private static readonly ColumnSnapshot Code = new("code", "Int", true, false, null);
    private static readonly ColumnSnapshot Age = new("age", "Int", true, false, null);
    private static readonly string[] OnlyId = ["id"];

    [Test]
    public async Task A_column_leaves_with_its_unique_and_check_constraints()
    {
        await using var database = await MigratedDatabase.CreateAsync();

        database.Capture(
            Members(
                [Id, Code, Age],
                new(ConstraintSnapshotKind.Unique, "member_code_key", ["code"], null),
                new(ConstraintSnapshotKind.Check, "member_age_min", ["age"], "\"age\" >= 0"),
                new(ConstraintSnapshotKind.Check, "member_check", [], "\"age\" < \"code\"")
            )
        );

        database.Capture(Members([Id]));

        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();
        await Assert.That(await database.QueryAsync(ColumnNames)).IsEquivalentTo(OnlyId);
    }

    private static SchemaSnapshot Members(
        IReadOnlyList<ColumnSnapshot> columns,
        params ConstraintSnapshot[] constraints
    ) => new(1, ["app"], [new TableSnapshot("app", "member", columns, constraints)]);
}
