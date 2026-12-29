using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

/// <summary>What the replay says of an index that cannot be created (063), in place of failing on it.</summary>
public sealed class IndexReplayTests
{
    private const string Created =
        "create module app; " + "create entity E { id: Int @primary; a: Int; b: Int; } ";

    [Test]
    [Arguments("add @index(missing);")]
    [Arguments("add @index(a, where: missing > 0);")]
    [Arguments("add @postgres::index(a, using: \"btre\");")]
    [Arguments("add @postgres::index(a, using: \"btre\"); drop a;")]
    public async Task A_removal_after_an_index_that_cannot_be_created_is_replayed(string clauses)
    {
        var text =
            Created
            + "alter entity E { add index(b, name: \"x\"); } "
            + $"alter entity E {{ {clauses} remove index(name: \"x\"); }}";

        var file = MigrationParser.Parse("migrations/0001_m.goml", text);

        var replay = MigrationReplay.Run([file], NamingConvention.SnakeCase);

        await Assert.That(replay.Final).IsNotNull();
    }

    // The rules of a schema hold in a migration: the table of an external entity is not made by it (049).
    [Test]
    [Arguments("external entity E { id: Int @primary; a: Int @index; }", "ORM551")]
    [Arguments(
        "external entity E { id: Int @primary; a: Int; rules { unique(a, where: a > 0); } }",
        ""
    )]
    public async Task An_external_entity_of_a_migration_takes_a_partial_unique_index_alone(
        string statement,
        string expected
    )
    {
        var file = MigrationParser.Parse(
            "migrations/0001_m.goml",
            "create module app; " + statement
        );

        var replay = MigrationReplay.Run([file], NamingConvention.SnakeCase);

        await Assert
            .That(string.Join(' ', replay.Diagnostics.Select(x => x.Descriptor.Id)))
            .IsEqualTo(expected);
    }

    // Read without its condition, it would take away the constraint and leave the index.
    [Test]
    [Arguments("where: b > 0")]
    [Arguments("where: \"b > 0\", language: \"sql\", name: \"u\"")]
    public async Task An_index_is_not_removed_as_a_constraint_over_its_members(string condition)
    {
        var file = MigrationParser.Parse(
            "migrations/0001_m.goml",
            Created
                + "alter entity E { add unique(a); } "
                + $"alter entity E {{ remove unique(a, {condition}); }}"
        );

        var said = file.Diagnostics.Single();

        await Assert.That(said.Message).Contains("index(name:");
    }

    [Test]
    public async Task A_member_of_a_record_takes_no_index_in_a_migration()
    {
        var file = MigrationParser.Parse(
            "migrations/0001_m.goml",
            "create module app; create entity E { id: Int @primary; "
                + "lines: List<record { a: Int @index; b: Int; }>(table: \"lines\"); }"
        );

        var ids = file.Diagnostics.Select(x => x.Descriptor.Id);

        await Assert.That(ids).IsEquivalentTo(["ORM413"]);
    }
}
