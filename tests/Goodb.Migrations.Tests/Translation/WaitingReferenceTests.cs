using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>
/// Feature 040: what a table says of a reference whose foreign key waits for a later statement of its migration.
/// </summary>
public sealed class WaitingReferenceTests
{
    private const string School = """
        create module school
        create entity Tenant { id: Int @primary }
        create entity Region { id: Int @primary }
        create entity Student { id: Int @primary; tenant: Tenant; rules { unique(tenant, id) } }
        create entity Enrollment {
            id: Int @primary
            tenant: Tenant
            student: Student by (tenant shared, id)
            tutor: Student by (tenant shared, id)
        }
        create entity Visit { id: Int @primary; tenant: Tenant; student: Student by (tenant shared, id) }
        """;

    private const string BothSides = """
        module school
        alter entity Student { alter tenant: Region }
        alter entity Enrollment { alter tenant: Region }
        alter entity Visit { alter tenant: Region }
        """;

    [Test]
    public async Task The_references_of_a_state_are_read_once_for_all_that_wait()
    {
        var replay = Replayed(School, BothSides);
        var between = replay.Steps.First(IsOfTheLast);
        var later = new CountedRenames();
        var earlier = new CountedRenames();

        var tables = PhysicalLowering.TablesOf(
            between.After,
            [new NearbyState(replay.Final, later)],
            NamingConvention.SnakeCase,
            [new NearbyState(between.Before, earlier)]
        );

        await Assert.That(replay.Diagnostics).IsEmpty();
        await Assert.That(tables.Sum(x => x.AwaitedForeignKeys.Count)).IsEqualTo(3);
        await Assert.That(later.Readings).IsEqualTo(1);
        await Assert.That(earlier.Readings).IsEqualTo(1);
    }

    [Test]
    public async Task The_key_of_a_reference_that_does_not_fit_says_that_it_waits_to_fit()
    {
        var keys = AwaitedAfterTheFirst(School, BothSides, "enrollment");

        await Assert.That(keys.Count).IsEqualTo(2);
        await Assert.That(keys.All(x => x.Wait is ForeignKeyWait.ForReferenceToFit)).IsTrue();
    }

    [Test]
    public async Task The_key_of_a_reference_to_a_later_entity_says_that_it_waits_for_its_target()
    {
        const string Later = """
            module school
            create entity Desk { id: Int @primary; room: Room }
            create entity Room { id: Int @primary }
            """;

        var keys = AwaitedAfterTheFirst(School, Later, "desk");

        await Assert.That(keys.Single().Wait).IsEqualTo(ForeignKeyWait.ForTarget);
    }

    [Test]
    public async Task The_key_of_a_reference_that_does_not_fit_a_later_entity_says_that_it_waits_to_fit()
    {
        const string Later = """
            module school
            create entity Desk { id: Int @primary; tenant: Tenant; room: Room by (tenant shared, id) }
            create entity Room { id: Int @primary; tenant: Region; rules { unique(tenant, id) } }
            alter entity Room { alter tenant: Tenant }
            """;

        var keys = AwaitedAfterTheFirst(School, Later, "desk");

        await Assert.That(keys.Single().Wait).IsEqualTo(ForeignKeyWait.ForReferenceToFit);
    }

    private static IReadOnlyList<PhysicalForeignKey> AwaitedAfterTheFirst(
        string schema,
        string change,
        string table
    )
    {
        var replay = Replayed(schema, change);
        var first = replay.Steps.First(IsOfTheLast);

        return PhysicalLowering
            .TablesOf(
                first.After,
                [
                    .. replay
                        .Steps.Where(IsOfTheLast)
                        .Skip(1)
                        .Select(x => new NearbyState(x.After, [])),
                ],
                NamingConvention.SnakeCase,
                [new NearbyState(first.Before, [])]
            )
            .Single(x => x.Declared.Table.Name == table)
            .AwaitedForeignKeys;
    }

    private static bool IsOfTheLast(ReplayStep step) => step.File.Path.Contains("0002");

    private static ReplayResult Replayed(params string[] files) =>
        MigrationReplay.Run(
            [.. files.Select((x, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m.goml", x))],
            NamingConvention.SnakeCase
        );

    private sealed class CountedRenames : IEnumerable<MemberRename>
    {
        public int Readings { get; private set; }

        public IEnumerator<MemberRename> GetEnumerator()
        {
            Readings++;

            return Enumerable.Empty<MemberRename>().GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }
}
