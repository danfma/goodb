using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Projects;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// A reference that the schema refuses is reported alone (086): what is checked after it neither stops the generator
/// (<c>CS8785</c>) nor adds an error that only follows from it.
/// </summary>
public sealed class RefusedReferenceColumnsTests
{
    private const string BaseEntities = """
        module p
        entity Year { id: Uuid @primary }
        entity Room {
          id: Uuid @primary
          year: Year
          note: String?
          rules { unique(year, id) }
        }
        """;

    private const string MarkWithWrongSharedReference = """
        entity Mark {
          id: Uuid @primary
          year_id: Uuid
          room_id: Uuid
          seen: Int
          room: Room by (year shared with year_id, id shared with room_id)
        }
        """;

    private const string SchemaWithConditionalUpdate =
        BaseEntities
        + "\n"
        + MarkWithWrongSharedReference
        + """

            record Item { k: Uuid; y: Uuid; r: Uuid; n: Int }
            mutation keep(all: List<Item>) {
              insert Mark m from i in all matched by m.id { m.id = i.k; m.year_id = i.y; m.room_id = i.r; m.seen = i.n }
              else update if m.seen < i.n { m.seen = i.n; m.room_id = i.r }
            }
            """;

    private const string SchemaWithUpdateSame =
        BaseEntities
        + "\n"
        + MarkWithWrongSharedReference
        + """

            record Item { k: Uuid; y: Uuid; r: Uuid; n: Int }
            mutation keep(all: List<Item>) {
              insert Mark m from i in all matched by m.id { m.id = i.k; m.year_id = i.y; m.room_id = i.r; m.seen = i.n }
              else update same
            }
            """;

    [Test]
    public async Task Wrong_shared_reference_with_conditional_else_update_reports_ORM351_alone_at_reference()
    {
        var result = Run(SchemaWithConditionalUpdate);

        await Assert.That(result.Results[0].Exception).IsNull();

        var diagnostic = await Assert.That(result.Diagnostics).HasSingleItem();

        await Assert.That(diagnostic!.Id).IsEqualTo("ORM351");

        await Assert
            .That(diagnostic.Location.GetLineSpan().StartLinePosition.Line)
            .IsEqualTo(LineOf(SchemaWithConditionalUpdate, "room: Room by"));

        await Assert
            .That(Check(SchemaWithConditionalUpdate).Diagnostics.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM351"]);
    }

    [Test]
    public async Task Wrong_shared_reference_with_else_update_same_reports_ORM351_alone_at_reference()
    {
        var result = Run(SchemaWithUpdateSame);

        await Assert.That(result.Results[0].Exception).IsNull();

        var diagnostic = await Assert.That(result.Diagnostics).HasSingleItem();

        await Assert.That(diagnostic!.Id).IsEqualTo("ORM351");

        await Assert
            .That(diagnostic.Location.GetLineSpan().StartLinePosition.Line)
            .IsEqualTo(LineOf(SchemaWithUpdateSame, "room: Room by"));

        await Assert
            .That(Check(SchemaWithUpdateSame).Diagnostics.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM351"]);
    }

    [Test]
    [Arguments(
        "mutation keep(all: List<Item>) { insert Mark m from i in all matched by m.id { m.id = i.k; m.year_id = i.y; m.room_id = i.r; m.seen = i.n } else keep returning m }"
    )]
    [Arguments(
        "mutation keep(all: List<Item>) { insert Mark m from i in all { m.id = i.k; m.year_id = i.y; m.room_id = i.r; m.seen = i.n } returning m order by i }"
    )]
    [Arguments(
        "mutation keep(k: Uuid, y: Uuid, r: Uuid, n: Int) { insert Mark m matched by m.id { m.id = k; m.year_id = y; m.room_id = r; m.seen = n } else keep returning m }"
    )]
    public async Task Refused_reference_brings_no_duplicate_column_to_keep_lookup_or_order_by_item(
        string mutation
    )
    {
        var schema =
            BaseEntities
            + "\n"
            + MarkWithWrongSharedReference
            + "\nrecord Item { k: Uuid; y: Uuid; r: Uuid; n: Int }\n"
            + mutation;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);
    }

    [Test]
    [Arguments("room: Room by (missing shared with year_id, id shared with room_id)", "ORM350")]
    [Arguments("room: Room by (id shared with room_id, id shared with room_id)", "ORM628")]
    [Arguments("room: Room by (note shared with year_id, id shared with room_id)", "ORM629")]
    [Arguments("room: Missing", "ORM002")]
    [Arguments("room: Base", "ORM096")]
    [Arguments("room: Keyless", "ORM166")]
    [Arguments("room: Room(year: year_id)", "ORM105")]
    public async Task Any_refused_reference_next_to_same_named_column_with_conditional_upsert_reports_only_its_error(
        string referenceDeclaration,
        string expectedId
    )
    {
        var schema = $$"""
            {{BaseEntities}}
            abstract entity Base { id: Uuid @primary }
            entity Keyless { code: String }
            entity Mark {
              id: Uuid @primary
              year_id: Uuid
              room_id: Uuid
              seen: Int
              {{referenceDeclaration}}
            }
            record Item { k: Uuid; y: Uuid; r: Uuid; n: Int }
            mutation keep(all: List<Item>) {
              insert Mark m from i in all matched by m.id { m.id = i.k; m.year_id = i.y; m.room_id = i.r; m.seen = i.n }
              else update if m.seen < i.n { m.seen = i.n; m.room_id = i.r }
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([expectedId]);
    }

    [Test]
    [Arguments("room: Room by (year shared with year_id, id)", "ORM351")]
    [Arguments("room: Missing", "ORM002")]
    [Arguments("room: Keyless", "ORM166")]
    public async Task Required_refused_reference_omitted_in_insert_does_not_report_missing_required_member(
        string referenceDeclaration,
        string expectedId
    )
    {
        var schema = $$"""
            {{BaseEntities}}
            entity Keyless { code: String }
            entity Mark {
              id: Uuid @primary
              year_id: Uuid
              {{referenceDeclaration}}
            }
            mutation add(k: Uuid, y: Uuid) {
              insert Mark m { m.id = k; m.year_id = y }
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([expectedId]);
    }

    [Test]
    [Arguments(
        "room: Room by (year shared with year_id, id shared with room_id)",
        "m.room = r",
        "ORM351"
    )]
    [Arguments(
        "room: Room by (year shared with year_id, id shared with room_id)",
        "m.room.id = r",
        "ORM351"
    )]
    [Arguments("room: Room by (missing)", "m.room = r", "ORM350")]
    [Arguments("room: Keyless", "m.room = \"not-a-uuid\"", "ORM166")]
    public async Task Assigning_a_refused_reference_reports_only_the_schema_error(
        string referenceDeclaration,
        string assignment,
        string expectedId
    )
    {
        var schema = $$"""
            {{BaseEntities}}
            entity Keyless { code: String }
            entity Mark {
              id: Uuid @primary
              year_id: Uuid
              room_id: Uuid
              {{referenceDeclaration}}
            }
            mutation add(k: Uuid, y: Uuid, r: Uuid) {
              insert Mark m { m.id = k; m.year_id = y; m.room_id = r; {{assignment}} }
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([expectedId]);
    }

    [Test]
    [Arguments("unique(room, id)")]
    [Arguments("index(room, id)")]
    [Arguments("check(room is not null)")]
    [Arguments("postgres::policy(room == session::tenant)")]
    public async Task Rules_referencing_a_refused_reference_do_not_report_follow_up_errors(
        string rule
    )
    {
        var schema = $$"""
            {{BaseEntities}}
            session tenant: Uuid
            entity Mark {
              id: Uuid @primary
              year_id: Uuid
              room_id: Uuid
              room: Room by (year shared with year_id, id shared with room_id)
              rules { {{rule}} }
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);
    }

    [Test]
    public async Task Matched_by_refused_reference_reports_only_the_schema_error()
    {
        var schema = $$"""
            {{BaseEntities}}
            entity Mark {
              id: Uuid @primary
              year_id: Uuid
              room_id: Uuid
              room: Room by (year shared with year_id, id shared with room_id) @unique
            }
            mutation add(k: Uuid, y: Uuid, r: Uuid) {
              insert Mark m matched by m.room { m.id = k; m.year_id = y; m.room_id = r }
              else discard
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);
    }

    [Test]
    [Arguments("query q(id: Uuid) { from m in Mark where m.room.id == id select m }")]
    [Arguments("query q(id: Uuid) { from m in Mark where m.room == id select m }")]
    [Arguments("query q() { from m in Mark where m.room is null select m }")]
    [Arguments("query q() { from m in Mark select m { id; room: { id } } }")]
    public async Task Query_through_a_refused_reference_does_not_crash_or_mislead(string query)
    {
        var schema = BaseEntities + "\n" + MarkWithWrongSharedReference + "\n" + query;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);
    }

    [Test]
    [Arguments(
        "room: Missing",
        "query q(id: Uuid) { from m in Mark where m.room.id == id select m }",
        "ORM002"
    )]
    [Arguments(
        "room: Base",
        "query q(id: Uuid) { from m in Mark where m.room.id == id select m }",
        "ORM096"
    )]
    [Arguments(
        "room: Base",
        "query q() { from m in Mark select m { id; room: { id } } }",
        "ORM096"
    )]
    public async Task Query_through_missing_or_abstract_reference_reports_only_the_schema_error(
        string referenceDeclaration,
        string query,
        string expectedId
    )
    {
        var schema = $$"""
            {{BaseEntities}}
            abstract entity Base { id: Uuid @primary }
            entity Mark {
              id: Uuid @primary
              {{referenceDeclaration}}
            }
            {{query}}
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([expectedId]);
    }

    [Test]
    [Arguments("marks: Set<Mark>", "query q() { from r in Room select r { id; marks: { id } } }")]
    [Arguments(
        "marks: Map<Uuid, Mark>(key: id)",
        "query q() { from r in Room select r { id; marks: { id } } }"
    )]
    [Arguments(
        "marks: List<Mark>(index: seq)",
        "mutation add(k: Uuid, y: Uuid, r: Uuid) { insert Mark m { m.id = k; m.year_id = y; m.room_id = r } }"
    )]
    public async Task Collection_backlinked_by_a_refused_reference_does_not_crash(
        string collection,
        string unit
    )
    {
        var schema = $$"""
            module p
            entity Year { id: Uuid @primary }
            entity Room {
              id: Uuid @primary
              year: Year
              {{collection}}
              rules { unique(year, id) }
            }
            entity Mark {
              id: Uuid @primary
              year_id: Uuid
              room_id: Uuid
              seq: Int
              room: Room by (year shared with year_id, id shared with room_id)
            }
            {{unit}}
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);
    }

    [Test]
    public async Task Refused_reference_with_composite_primary_key_does_not_report_ORM028()
    {
        var schema = $$"""
            {{BaseEntities}}
            entity Mark {
              id: Uuid
              year_id: Uuid
              room_id: Uuid
              room: Room by (year shared with year_id, id shared with room_id)
              rules { primary(id, room_id) }
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);
    }

    [Test]
    [Arguments("b: B by (c, id)")]
    [Arguments("b: B by (c.id, id)")]
    [Arguments("c: C; b: B by (c shared, id)")]
    public async Task Chained_reference_through_a_refused_target_reference_does_not_emit_follow_up_error(
        string ownerMembers
    )
    {
        var schema = $$"""
            module p
            entity C { id: Int @primary }
            entity B {
              id: Int @primary
              c: C by (missing)
              rules { unique(c, id) }
            }
            entity A {
              id: Int @primary
              {{ownerMembers}}
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM350"]);
    }

    [Test]
    [Arguments("c: Missing", "ORM002")]
    [Arguments("c: Base", "ORM096")]
    public async Task Chained_reference_through_missing_or_abstract_target_reference_does_not_report_ORM629(
        string targetReference,
        string expectedId
    )
    {
        var schema = $$"""
            module p
            abstract entity Base { id: Int @primary }
            entity B {
              id: Int @primary
              {{targetReference}}
              rules { unique(c, id) }
            }
            entity A {
              id: Int @primary
              b: B by (c, id)
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([expectedId]);
    }

    [Test]
    [Arguments("c: C(missing: id)", "ORM105")]
    [Arguments("c: C by (missing)", "ORM350")]
    public async Task Chained_shared_reference_whose_owner_holder_is_refused_does_not_report_ORM351(
        string holderDeclaration,
        string expectedId
    )
    {
        var schema = $$"""
            module p
            entity C { id: Int @primary }
            entity B {
              id: Int @primary
              c: C
              rules { unique(c, id) }
            }
            entity A {
              id: Int @primary
              {{holderDeclaration}}
              b: B by (c shared, id)
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([expectedId]);
    }

    [Test]
    public async Task Multi_file_chained_refused_reference_with_index_and_unique_does_not_crash_generator()
    {
        var result = RunFiles(
            (
                "schema/first.goql",
                """
                module p
                entity C { id: Int @primary }
                entity B {
                  id: Int @primary
                  c: C by (missing)
                  rules { unique(c, id) }
                }
                """
            ),
            (
                "schema/second.goql",
                """
                module p
                entity A {
                  id: Int @primary
                  b: B by (c, id)
                  rules {
                    index(b, id)
                    unique(b, id)
                  }
                }
                """
            )
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM350"]);
    }

    [Test]
    public async Task Multi_file_composite_primary_key_with_refused_reference_does_not_crash_generator()
    {
        var result = RunFiles(
            (
                "schema/first.goql",
                """
                module p
                entity Room { id: Uuid @primary }
                entity Seat {
                  room: Room by (missing)
                  n: Int
                  rules { primary(room, n) }
                }
                """
            ),
            (
                "schema/second.goql",
                """
                module p
                entity Ticket {
                  id: Uuid @primary
                  seat: Seat
                  rules {
                    index(seat, id)
                    unique(seat, id)
                  }
                }
                """
            )
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM350"]);
    }

    [Test]
    public async Task Multi_file_policy_and_unique_over_refused_reference_does_not_crash_policy_warnings()
    {
        var result = RunFiles(
            (
                "schema/first.goql",
                """
                module p
                session tenant: Int
                entity C { id: Int @primary }
                entity B {
                  id: Int @primary
                  tenant: Int
                  c: C by (missing)
                  rules {
                    unique(c, id)
                    postgres::policy(tenant == session::tenant)
                  }
                }
                """
            ),
            (
                "schema/second.goql",
                """
                module p
                entity A {
                  id: Int @primary
                  tenant: Int
                  b: B by (c, id)
                  rules {
                    unique(b, id)
                    postgres::policy(tenant == session::tenant)
                  }
                }
                """
            )
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM350"]);
    }

    [Test]
    public async Task Unit_of_another_file_that_reaches_a_refused_reference_adds_no_error()
    {
        const string units = """
            module p
            record Item { k: Uuid; y: Uuid; r: Uuid; n: Int }
            mutation keep(all: List<Item>) {
              insert Mark m from i in all matched by m.id { m.id = i.k; m.year_id = i.y; m.room_id = i.r; m.seen = i.n }
              else update same
            }
            """;

        var result = RunFiles(
            ("schema/first.goql", BaseEntities + "\n" + MarkWithWrongSharedReference),
            ("schema/second.goql", units)
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM351"]);
    }

    [Test]
    public async Task Error_of_a_unit_that_does_not_name_the_refused_reference_is_still_reported()
    {
        const string query = "query q() { from m in Mark where m.unknown == 1 select m }";

        var result = Run(BaseEntities + "\n" + MarkWithWrongSharedReference + "\n" + query);

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert
            .That(result.Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(["ORM351", "ORM011"]);
    }

    [Test]
    public async Task Key_read_through_a_refused_reference_of_its_target_does_not_stop_the_generator()
    {
        var schema = $$"""
            {{BaseEntities}}
            entity Seat {
              room: Room by (missing)
              n: Int
              rules { primary(room, n) }
            }
            entity Ticket { id: Uuid @primary; seat: Seat }
            query q(r: Room) { from t in Ticket where t.seat.room == r select t }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM350"]);
    }

    [Test]
    public async Task References_refused_for_each_other_are_each_reported()
    {
        const string schema = """
            module p
            entity C { id: Int @primary }
            entity B {
              id: Int @primary
              c: C
              rules { unique(c, id) }
            }
            entity A {
              id: Int @primary
              first: A by (second shared, id)
              second: A by (first shared, id)
              rules { unique(first, id); unique(second, id) }
            }
            """;

        var result = Run(schema);

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert
            .That(result.Diagnostics.Select(x => x.Id).Distinct())
            .IsEquivalentTo(["ORM351"]);

        await Assert.That(result.Diagnostics.Length).IsEqualTo(2);
    }

    private static GeneratorDriverRunResult Run(string schema) =>
        RunFiles(("schema/app.goql", schema));

    private static GeneratorDriverRunResult RunFiles(params (string Path, string Text)[] files) =>
        GeneratorTestHarness
            .CreateDriver([.. files.Select(x => new TestAdditionalText(x.Path, x.Text))])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    private static CheckedProject Check(string schema) =>
        ProjectCheck.Run(
            [new ProjectFile("schema/app.goql", schema)],
            new ProjectSettings("", "", NamingConvention.SnakeCase, default)
        );

    private static int LineOf(string source, string snippet)
    {
        var lines = source.Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(snippet, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
