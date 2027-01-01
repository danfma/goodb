using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>099: a view is offered where rows are read, and nowhere that a table or a key is asked for.</summary>
public sealed class CompletionViewTests
{
    private const string Sales = """
        module sales
        entity Sale { id: Int @primary; amount: Int }
        view Large { from s in Sale where s.amount > 10 select { s.id; s.amount } }
        external view Legacy { id: Int; amount: Int }

        """;

    [Test]
    [Arguments("query q() { from l in |")]
    [Arguments("view Other { from l in |")]
    public async Task It_is_offered_as_what_is_read(string unit)
    {
        await Assert
            .That(Asked.Labels(Sales + unit))
            .Contains("Large")
            .And.Contains("Legacy")
            .And.Contains("Sale");
    }

    [Test]
    public async Task One_that_something_else_makes_is_offered_after_external()
    {
        await Assert
            .That(Asked.Labels(Sales + "external |"))
            .Contains("view")
            .And.Contains("entity");
    }

    [Test]
    [Arguments("entity Note { id: Int @primary; about: | }")]
    [Arguments("entity Note { id: Int @primary; seen: List<|> }")]
    [Arguments("record Note { about: | }")]
    [Arguments("query q(about: |) { from s in Sale select s }")]
    [Arguments("mutation m() { delete | }")]
    public async Task It_is_not_offered_as_what_has_a_table(string declaration)
    {
        await Assert
            .That(Asked.Labels(Sales + declaration))
            .DoesNotContain("Large")
            .And.DoesNotContain("Legacy")
            .And.Contains("Sale");
    }

    [Test]
    [Arguments("mutation m() { delete sales.| }")]
    [Arguments("mutation m() { insert sales.| }")]
    [Arguments("mutation m() { update sales.| }")]
    public async Task It_is_not_offered_after_its_module_as_what_is_written(string unit)
    {
        await Assert.That(Asked.Labels(Sales + unit)).DoesNotContain("Large").And.Contains("Sale");
    }

    [Test]
    [Arguments("mutation m() { delete | }")]
    [Arguments("mutation m() { delete sales.| }")]
    public async Task An_alias_of_it_is_not_offered_as_what_is_written(string unit)
    {
        const string Aliases = """
            alias Big = Large
            alias Sold = Sale

            """;

        await Assert
            .That(Asked.Labels(Sales + Aliases + unit))
            .DoesNotContain("Big")
            .And.Contains("Sold");
    }

    [Test]
    [Arguments("view Other { from l in Line select { l.id; l.| } }")]
    [Arguments("query q() { from l in Line select { l.id; l.| } }")]
    public async Task A_reference_is_offered_as_what_is_selected(string unit)
    {
        const string Lines = "entity Line { id: Int @primary; sale: Sale; note: String }\n";

        await Assert.That(Asked.Labels(Sales + Lines + unit)).Contains("sale").And.Contains("note");
    }

    [Test]
    public async Task A_reference_is_not_offered_as_what_is_returned()
    {
        const string Lines = "entity Line { id: Int @primary; sale: Sale; note: String }\n";

        await Assert
            .That(
                Asked.Labels(
                    Sales
                        + Lines
                        + "mutation m() { delete Line l where l.id == 1 returning one { l.id; l.| } }"
                )
            )
            .Contains("note")
            .And.DoesNotContain("sale");
    }

    private const string Baskets = """
        module shop
        entity Sale { id: Int @primary }
        entity Basket {
          id: Int @primary
          sale: Sale
          note: String
          labels: Set<String>
          tags: Set<String>(table: "basket_tags")
          codes: Set<String>(from: Code, value: text)
          stops: List<Stop>(table: "basket_stops")
          lines: Bag<Line>
          extras: Set<Extra>(owner: basket)
        }
        record Stop { name: String }
        entity Code { id: Int @primary; basket: Basket; text: String }
        entity Line { id: Int @primary; basket: Basket }
        entity Extra { id: Int @primary; basket: Basket }
        extension Basket { doubled { this.id * 2 } }

        """;

    // A list offers what may be written in it, and nothing else.
    [Test]
    [Arguments("query q() { from b in Basket select { b.id; b.| } }")]
    [Arguments("view Other { from b in Basket select { b.id; b.| } }")]
    [Arguments(
        "query q() { from s in Sale select { id = s.id; n = count(from b in Basket select { b.| }) } }"
    )]
    [Arguments(
        "query q() { from s in Sale select { id = s.id; n = any(from b in Basket select { b.| }) } }"
    )]
    [Arguments(
        "view Other { from s in Sale select { id = s.id; n = count(from b in Basket select { b.| }) } }"
    )]
    [Arguments(
        "query q() { from b in Basket group b by b.note into g select { note = g.note; n = count(from x in g select { x.| }) } }"
    )]
    [Arguments("query q() { from x in (from b in Basket select { b.id; b.| }) select x }")]
    [Arguments(
        "query q() { from b in Basket select { b.id; more = (from c in Basket select { c.| }) } }"
    )]
    [Arguments("query q() { from b in Basket select distinct { b.id; b.| } }")]
    [Arguments("query q() { from x in (from b in Basket select distinct { b.id; b.| }) select x }")]
    [Arguments(
        "query q() { from s in Sale select { id = s.id; n = count(from b in Basket select distinct { b.| }) } }"
    )]
    [Arguments(
        "query q() { from s in Sale select { id = s.id; n = any(from b in Basket select distinct { b.| }) } }"
    )]
    [Arguments(
        "query q() { from s in Sale select { id = s.id; n = any(from b in Basket skip 1 select distinct { b.| }) } }"
    )]
    [Arguments(
        "query q() { from s in Sale select { id = s.id; n = any(from b in Basket take 1 select distinct { b.| }) } }"
    )]
    [Arguments(
        "query q() { from s in Sale select { id = s.id; n = any(from b in Basket order by b.id pick 1 per b.sale.id select distinct { b.| }) } }"
    )]
    [Arguments(
        "query q() { let p = (from b in Basket select { b.id; b.| }) from x in p select x }"
    )]
    [Arguments(
        "query q() { let p = (from b in Basket select distinct { b.id; b.| }) from x in p select x }"
    )]
    [Arguments(
        "query q() { let p = (from b in Basket select { b.id; b.| }) select { n = count(from x in p select x) } }"
    )]
    [Arguments(
        "query q() { let p = (from b in Basket select { b.id; b.| }) from s in Sale select { s.id; p } }"
    )]
    [Arguments("query q() { let p = (from b in Basket select { b.id; b.| }) select { p } }")]
    [Arguments(
        "query q() { from s in Sale let p = (from b in Basket select { b.id; b.| }) select { id = s.id; p } }"
    )]
    [Arguments(
        "query q() { from s in Sale let p = (from b in Basket select { b.id; b.| }) select { id = s.id; n = count(from x in p select x) } }"
    )]
    public async Task What_is_offered_in_a_select_is_what_it_accepts(string unit)
    {
        string[] members =
        [
            "sale",
            "note",
            "labels",
            "tags",
            "codes",
            "stops",
            "lines",
            "extras",
            "doubled",
        ];

        var offered = Asked.Labels(Baskets + unit);
        var wrong = members
            .Where(x => offered.Contains(x) != IsAccepted(Baskets + unit.Replace("|", x)))
            .Select(x =>
                offered.Contains(x) ? $"{x} is offered and refused" : $"{x} is not offered"
            )
            .ToList();

        await Assert.That(string.Join(", ", wrong)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_reference_is_not_offered_in_a_named_query_that_also_joins()
    {
        const string unit =
            "query q() { let p = (from b in Basket select { b.id; b.note }) let r = (from b in Basket select { b.id; b.| }) from x in p also r select x }";

        await Assert.That(Asked.Labels(Baskets + unit)).Contains("note").And.DoesNotContain("sale");
    }

    // A name that is written as the word of a unit does not end the look for the source.
    [Test]
    [Arguments("query")]
    [Arguments("mutation")]
    [Arguments("view")]
    public async Task A_reference_is_not_offered_in_a_source_after_a_name_that_is_a_word_of_units(
        string name
    )
    {
        var unit =
            $"query q({name}: Int) {{ let p = (from b in Basket where b.id == {name} where (b.id > 0) select {{ b.id; b.| }}) let r = (from b in Basket where b.id == {name} where (b.id > 0) select {{ b.id }})\n let t = (from b in Basket where b.id == {name} select {{ b.id }}) from x in p select x }}";

        await Assert.That(Asked.Labels(Baskets + unit)).Contains("note").And.DoesNotContain("sale");
    }

    // A query that is not closed yet does not take the source of the next unit for its own.
    [Test]
    public async Task A_reference_is_offered_in_a_named_query_that_is_no_source_yet()
    {
        string[] units =
        [
            "query q() { let p = (from b in Basket select { b.id; b.|",
            "query q() { let p = (from b in Basket select { b.id; b.| })",
        ];

        string[] headers =
        [
            "query r()",
            "query r(id: Int)",
            "stream query r()",
            "mutation r()",
            "view R",
            "@materialized view R",
        ];

        var wrong = units
            .SelectMany(unit =>
                headers.Select(header =>
                    $"{unit}\n{header} {{ let p = (from b in Basket select {{ b.id }}) from x in p select x }}"
                )
            )
            .Where(text => !Asked.Labels(Baskets + text).Contains("sale"));

        await Assert.That(string.Join("\n", wrong)).IsEqualTo(string.Empty);
    }

    private static bool IsAccepted(string text) =>
        ProjectCheck
            .Run([new ProjectFile("/sample/a.goql", text)], RepositoryProjects.Settings)
            .Diagnostics.All(x => !x.IsError);

    [Test]
    [Arguments("@|")]
    [Arguments("@| view Kept { from s in Sale select { s.id } }")]
    public async Task What_keeps_its_rows_is_offered_before_it(string declaration)
    {
        await Assert
            .That(Asked.Labels(Sales + declaration))
            .Contains("materialized")
            .And.Contains("table");
    }

    [Test]
    [Arguments("@| external view Kept { id: Int }")]
    [Arguments("@| entity Kept { id: Int @primary }")]
    public async Task What_keeps_its_rows_is_not_offered_before_another(string declaration)
    {
        await Assert.That(Asked.Labels(Sales + declaration)).DoesNotContain("materialized");
    }

    [Test]
    public async Task The_rules_are_offered_after_the_query_of_one_that_keeps_its_rows()
    {
        const string query = "view Kept { from s in Sale select { s.id } |";

        await Assert.That(Asked.Labels($"{Sales}@materialized {query} }}")).Contains("rules");
        await Assert.That(Asked.Labels($"{Sales}{query} }}")).DoesNotContain("rules");
    }

    [Test]
    public async Task Its_rules_offer_no_function()
    {
        const string function = "function lower(value: String): String = \"lower\"\n";

        await Assert
            .That(
                Asked.Labels(
                    $"{Sales}{function}@materialized view Kept {{ from s in Sale select {{ s.id }} rules {{ index(|) }} }}"
                )
            )
            .Contains("id")
            .And.DoesNotContain("lower");
    }

    [Test]
    public async Task Its_rules_offer_a_key_and_indexes_over_its_members()
    {
        const string kept =
            "@materialized view Kept { from s in Sale select { s.id; twice = s.amount * 2 } rules { ";

        await Assert
            .That(Asked.Labels($"{Sales}{kept}| }} }}"))
            .Contains("primary")
            .And.Contains("unique")
            .And.Contains("index")
            .And.DoesNotContain("check")
            .And.DoesNotContain("policy");

        await Assert
            .That(Asked.Labels($"{Sales}{kept}primary(|) }} }}"))
            .Contains("id")
            .And.Contains("twice")
            .And.DoesNotContain("amount");
    }

    [Test]
    public async Task What_a_mutation_refreshes_is_one_that_keeps_its_rows()
    {
        const string kept =
            "@materialized view Kept { from s in Sale select { s.id } rules { primary(id) } }\n";

        await Assert.That(Asked.Labels($"{Sales}{kept}mutation m() {{ | }}")).Contains("refresh");

        await Assert
            .That(Asked.Labels($"{Sales}{kept}mutation m() {{ refresh | }}"))
            .Contains("Kept")
            .And.DoesNotContain("Large")
            .And.DoesNotContain("Legacy")
            .And.DoesNotContain("Sale");

        await Assert
            .That(Asked.Labels($"{Sales}{kept}mutation m() {{ refresh Kept | }}"))
            .Contains("concurrently");
    }
}
