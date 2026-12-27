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
            + "alter entity E { add @index(b, name: \"x\"); } "
            + $"alter entity E {{ {clauses} remove @index(name: \"x\"); }}";

        var file = MigrationParser.Parse("migrations/0001_m.goml", text);

        var replay = MigrationReplay.Run([file], NamingConvention.SnakeCase);

        await Assert.That(replay.Final).IsNotNull();
    }

    // The rules of a schema hold in a migration: the table of an external entity is not made by it (049).
    [Test]
    [Arguments("external @index(a) entity E { id: Int @primary; a: Int; }", "ORM551")]
    [Arguments("external @unique(a, where: a > 0) entity E { id: Int @primary; a: Int; }", "")]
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
}
