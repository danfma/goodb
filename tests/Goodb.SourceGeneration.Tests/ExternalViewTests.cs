using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>external view</c>: a view that the project reads and does not make (099).</summary>
public sealed class ExternalViewTests
{
    private const string Revenue =
        "external view Revenue { writer: Author; day: Date; total: Decimal; note: String? }";

    [Test]
    [Arguments("query q() { from r in Revenue where r.total > 3 select r }")]
    [Arguments("stream query q() { from r in Revenue select r }")]
    [Arguments("query q() { from r in Revenue select { r.day; by = r.writer.name } }")]
    [Arguments(
        "query q() { from a in Article join r in Revenue on r.writer.id == a.writer.id select { a.id; r.total } }"
    )]
    [Arguments("view Large { from r in Revenue where r.total > 100 select { r.writer; r.total } }")]
    public async Task It_is_read_where_an_entity_is(string reader)
    {
        await Assert.That(UnitRun.Diagnostics($"{Revenue}\n{reader}")).IsEmpty();
        await Assert.That(UnitRun.Diagnostics($"{reader}\n{Revenue}")).IsEmpty();
    }

    // What the error of an external entity over a view (ORM436) writes in place of 'GetAsync'.
    [Test]
    [Arguments("query revenue_by_day(day: Date) { from r in Revenue where r.day == day select r }")]
    [Arguments(
        "query revenue_by_writer_and_day(writer: Author, day: Date) { from r in Revenue where r.writer == writer && r.day == day select r }"
    )]
    public async Task The_query_in_place_of_a_key_is_accepted(string query)
    {
        await Assert.That(UnitRun.Diagnostics($"{Revenue}\n{query}")).IsEmpty();
    }

    [Test]
    public async Task It_takes_the_names_and_the_types_of_the_database()
    {
        var generated = UnitRun.Generated(
            """
            @table("revenue_v", schema: "read")
            external view Revenue { day: Date @column("on_day"); total: Decimal @postgres::column_type("numeric(12,2)") }
            query q() { from r in Revenue select r }
            """
        );

        await Assert.That(generated).Contains("read").And.Contains("revenue_v");
        await Assert.That(generated).Contains("on_day");
    }

    [Test]
    public async Task Nothing_creates_it_and_nothing_gets_it_by_a_key()
    {
        var generated = UnitRun
            .Of($"{Revenue}\nquery q() {{ from r in Revenue select r }}")
            .GeneratedTrees.Select(x => x.ToString())
            .ToList();

        var binding = generated.Single(x => x.Contains("class RevenueBinding :"));

        await Assert.That(binding).DoesNotContain("CREATE ").And.DoesNotContain("GetAsync");
        await Assert.That(generated.Any(x => x.Contains("RevenueKey"))).IsFalse();
    }

    [Test]
    [Arguments("mutation m() { insert Revenue r { r.total = 1 } }")]
    [Arguments("mutation m() { update Revenue r where r.total == 1 set { r.total = 2 } }")]
    [Arguments("mutation m() { delete Revenue r where r.total == 1 }")]
    public async Task It_is_never_written(string mutation)
    {
        var said = UnitRun.Diagnostics($"{Revenue}\n{mutation}");

        await Assert.That(said).HasSingleItem();
        await Assert
            .That(said[0])
            .IsEqualTo(
                "ORM689 'Revenue': 'Revenue' is an external view, which is read and never written"
            );
    }

    [Test]
    public async Task What_a_view_over_it_reads_is_not_said_to_be_written()
    {
        var said = UnitRun.Diagnostics(
            $"{Revenue}\nview Large {{ from r in Revenue select {{ r.total }} }}\nmutation m() {{ delete Large l where l.total == 1 }}"
        );

        await Assert
            .That(said.Single())
            .IsEqualTo("ORM689 'Large': 'Large' is a view, which is read and never written");
    }

    [Test]
    public async Task Its_rows_are_not_locked()
    {
        var said = UnitRun.Diagnostics(
            $"{Revenue}\nquery q() {{ from r in Revenue lock r to delete select r }}"
        );

        await Assert.That(said.Single()).StartsWith("ORM491").And.Contains("'Revenue' is a view");
    }

    [Test]
    [Arguments("entity Note { id: Int @primary; about: Revenue }", "Reference 'about' targets")]
    [Arguments("entity Note { id: Int @primary; seen: List<Revenue> }", "'seen' targets")]
    [Arguments(
        "entity Note { id: Int @primary; seen: List<Revenue>(table: \"seen\") }",
        "Collection 'seen' holds"
    )]
    [Arguments("record Note { about: Revenue }", "Reference 'about' targets")]
    public async Task No_reference_leads_to_it(string declared, string expected)
    {
        var said = UnitRun.Diagnostics($"{Revenue}\n{declared}");

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).StartsWith("ORM689").And.Contains(expected);
    }

    [Test]
    [Arguments(
        "day: Date @primary; total: Decimal",
        "@primary",
        "'Bad' is an external view, which has no key and no rules; remove '@primary', and read by 'day' with a query that compares it"
    )]
    [Arguments(
        "day: Date; total: Decimal; rules { primary(day, total) }",
        "rules",
        "'Bad' is an external view, which has no key and no rules; remove 'rules', and read by 'day' with a query that compares it"
    )]
    [Arguments(
        "day: Date; total: Decimal; rules { unique(day, total) }",
        "rules",
        "'Bad' is an external view, which has no key and no rules; remove 'rules'"
    )]
    [Arguments(
        "day: Date @unique; total: Decimal",
        "@unique",
        "'Bad' is an external view, which has no key and no rules; remove '@unique'"
    )]
    [Arguments(
        "day: Date; total: Decimal @default(1)",
        "@default",
        "'Bad' is an external view, whose members take '@column' and '@postgres::column_type' alone; remove '@default'"
    )]
    [Arguments(
        "day: Date; tags: Set<Tag>",
        "tags",
        "'Bad' is an external view, whose members are columns, and 'tags' has none; read 'Tag' in a query"
    )]
    public async Task What_it_does_not_take_is_an_error(string members, string at, string expected)
    {
        var said = UnitRun.Diagnostics($"external view Bad {{ {members} }}");

        await Assert.That(said).HasSingleItem();
        await Assert.That(said[0]).IsEqualTo($"ORM688 '{at}': {expected}");
    }

    [Test]
    public async Task It_extends_nothing()
    {
        var said = UnitRun.Diagnostics(
            "trait Dated { day: Date }\nexternal view Bad extending Dated { total: Decimal }"
        );

        await Assert
            .That(said.Single())
            .IsEqualTo(
                "ORM688 'Bad': 'Bad' is an external view, which extends nothing; write the members of 'Dated' in it"
            );
    }

    [Test]
    public async Task It_takes_a_name_of_the_database_and_no_other_annotation()
    {
        var said = UnitRun.Diagnostics("@unique external view Bad { total: Decimal }");

        await Assert.That(said.Single()).Contains("'@unique' does not go on an external view");
    }

    [Test]
    [Arguments("external view Article { total: Decimal }", "ORM013")]
    [Arguments(
        "external view Twice { total: Decimal } external view Twice { total: Decimal }",
        "ORM013"
    )]
    [Arguments(
        "external view Twice { total: Decimal } view Twice { from a in Article select { a.title } }",
        "ORM013"
    )]
    [Arguments("@table(\"author\") external view Other { total: Decimal }", "ORM013")]
    [Arguments("external view Bad { }", "ORM688")]
    public async Task Its_name_is_that_of_one_thing_and_it_has_a_column(string declared, string id)
    {
        await Assert.That(UnitRun.DiagnosticIds(declared)).Contains(id);
    }

    [Test]
    public async Task What_stands_after_external_is_an_entity_or_a_view()
    {
        var said = UnitRun.Diagnostics("external trait Bad { total: Decimal }");

        await Assert
            .That(said.Single())
            .IsEqualTo(
                "ORM430 'external': 'external' stands before 'entity' or 'view' alone: write 'external entity Name { … }' or 'external view Name { … }'"
            );
    }
}
