using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What is wrong with a <c>let</c>, a query in parentheses, an aggregate or a join (026).</summary>
public sealed class SubqueryDiagnosticsTests
{
    [Test]
    // Out of scope.
    [Arguments("from a in Article group a by a.title select a", "ORM615")]
    [Arguments("from a in Article traverse a.tags select a", "ORM140")]
    [Arguments("from a in Article from t in a.tags select a", "ORM140")]
    [Arguments("from x in ids select x", "ORM140")]
    [Arguments("from a in Article join t in a.tags on t.id == a.id select a", "ORM140")]
    [Arguments(
        "from a in Article let k = a.tags; select { n = (from x in k select x.label) }",
        "ORM140"
    )]
    // Conditional access.
    [Arguments(
        "from a in Article left join t in Tag on t.label == a.title select { x = t.label }",
        "ORM141"
    )]
    [Arguments("from a in Article select { x = a?.title }", "ORM142")]
    [Arguments(
        "from a in Article join t in Tag on t.label == a.title select { x = t?.label }",
        "ORM142"
    )]
    // Collections where they cannot be.
    [Arguments("from a in Article where a.tags select a", "ORM065")]
    [Arguments("from a in Article where (from t in a.tags select t) == 1 select a", "ORM143")]
    [Arguments("from a in Article select { n = sum(a.tags) }", "ORM610")]
    [Arguments("from a in Article select { n = sum(from t in a.tags select t.label) }", "ORM611")]
    [Arguments("from a in Article where all(a.tags) select a", "ORM610")]
    [Arguments("from a in Article select { n = count(1) }", "ORM610")]
    [Arguments("from a in Article select { n = (from t in a.tags select t) }", "ORM065")]
    [Arguments("from a in Article select { n = a.tags }", "ORM065")]
    [Arguments("from a in Article select { n = count(a.writer) }", "ORM610")]
    [Arguments(
        "from a in Article select { n = (from t in a.tags select { x = (from u in Tag select u.label) }) }",
        "ORM037"
    )]
    // Distinct.
    [Arguments("from a in Article order by a.id select distinct { t = a.title }", "ORM144")]
    [Arguments(
        "from a in Article select { n = (from t in a.tags order by t.id select distinct t.label) }",
        "ORM144"
    )]
    [Arguments(
        "from a in Article select { n = count(from t in a.tags order by t.id take 1 select distinct t.label) }",
        "ORM144"
    )]
    // A shape in a distinct that is counted is checked as the one of a list.
    [Arguments(
        "from a in Article select { n = count(from t in a.tags select distinct x { label }) }",
        "ORM022"
    )]
    [Arguments(
        "from a in Article select { n = count(from t in a.tags select distinct t { nothing }) }",
        "ORM011"
    )]
    [Arguments(
        "from a in Article select { n = count(from x in Article select distinct x { tags: { label } }) }",
        "ORM037"
    )]
    // A page without an order.
    [Arguments(
        "from a in Article select { n = (from t in a.tags take 1 select t.label) }",
        "ORM067"
    )]
    [Arguments(
        "from a in Article order by a.id take 1 order by a.title skip 1 take 1 select a",
        ""
    )]
    public async Task A_query_reports_what_is_wrong(string body, string expected)
    {
        var diagnostics = UnitRun.Diagnostics($"query q(ids: List<Uuid>) {{ {body} }}");

        if (expected.Length == 0)
        {
            await Assert.That(diagnostics).IsEmpty();
            return;
        }

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith(expected);
    }

    [Test]
    [Arguments("order by a.words * 2 select distinct { v = a.words * 2 }")]
    [Arguments("order by a.price * a.words select distinct { v = a.price * a.words }")]
    [Arguments("order by a.editor.name ?? \"x\" select distinct { v = a.editor.name ?? \"x\" }")]
    [Arguments("order by count(a.tags) select distinct { v = count(a.tags) }")]
    public async Task A_distinct_result_is_ordered_by_a_computed_value_it_selects(string clauses)
    {
        await Assert
            .That(UnitRun.Diagnostics($"query q() {{ from a in Article {clauses} }}"))
            .IsEmpty();
    }

    // As many values made of one another as a query takes: opened to what they compute, they would double with each.
    [Test]
    public async Task A_distinct_result_of_values_made_of_one_another_is_judged_at_once()
    {
        var lets = string.Concat(
            Enumerable
                .Range(1, 31)
                .Select(i => $"let v{i} = v{i - 1} + v{i - 1}; ".Replace("v0", "a.words"))
        );

        var diagnosing = Task.Run(() =>
            UnitRun.Diagnostics(
                $"query q() {{ from a in Article {lets} order by v31 select distinct {{ n = v31 }} }}"
            )
        );

        await Assert.That(await diagnosing.WaitAsync(TimeSpan.FromMinutes(1))).IsEmpty();
    }

    // The key that chose the page breaks the ties of the new order where it is selected (FR-003).
    [Test]
    [Arguments("a.words * 2", "a.words * 2")]
    [Arguments("a.words * x", "a.words * x")]
    [Arguments("a.words * x", "(a.words * (x))")]
    [Arguments("a.price * a.words", "a.price * a.words")]
    [Arguments("count(a.tags)", "count(a.tags)")]
    [Arguments("w", "a.words * 3")]
    [Arguments("a.words * 3", "w")]
    public async Task A_computed_key_of_an_earlier_page_stays_a_key_of_the_distinct_result(
        string key,
        string selected
    )
    {
        var generated = UnitRun.Generated(
            $"query q(x: Int) {{ from a in Article let w = a.words * 3; order by {key} take 4 order by a.title select distinct {{ a.title; v = {selected} }} }}"
        );

        var last = generated.LastIndexOf("ORDER BY ", System.StringComparison.Ordinal);
        var keys = generated[last..].Split('\n')[0];

        await Assert.That(keys).Contains("\"title\" ASC, ");
    }

    [Test]
    // A diagnostic about the query as a whole points at its name, not at the start of the file.
    public async Task A_distinct_result_ordered_by_what_it_does_not_select_points_at_the_query()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q() { from a in Article order by a.id select distinct { t = a.title } }"
        );

        await Assert.That(diagnostics[0]).StartsWith("ORM144 'q':");
    }

    [Test]
    [Arguments("update Article a where any(a.tags) set { a.done = true }")]
    [Arguments("delete Article a where any(from t in a.tags)")]
    public async Task A_mutation_does_not_read_a_collection(string body)
    {
        var diagnostics = UnitRun.Diagnostics($"mutation m() {{ {body} }}");

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith("ORM612");
    }

    [Test]
    public async Task A_value_that_nothing_reads_is_not_written_and_is_still_checked()
    {
        var sql = UnitRun.Generated(
            "query q(n: Int) { from a in Article let x = a.words + n; select a }"
        );

        await Assert.That(sql).DoesNotContain("\"words\" + ");

        var diagnostics = UnitRun.Diagnostics(
            "query q() { from a in Article let x = a.nothing; select a }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
    }

    [Test]
    public async Task A_value_read_twice_is_computed_once()
    {
        var sql = UnitRun.Generated(
            "query q() { from a in Article let x = a.words * 3; order by a.id select { p = x; q = x } }"
        );

        await Assert.That(sql).Contains("OFFSET 0) \"$x\"");
        await Assert.That(sql).Contains("AS MATERIALIZED");
    }

    [Test]
    // Parentheses around a path leave it a path: a column, which is read and not computed.
    public async Task A_path_in_parentheses_read_twice_stays_a_path()
    {
        var declarations = "entity Document { id: Int @primary; doc: Json }\n";
        var query =
            "query q(p: String) { from d in Document let a = ((d.doc)); where a == p && a != p select d }";

        await Assert.That(UnitRun.Diagnostics(declarations + query)).IsEmpty();
        await Assert
            .That(UnitRun.Generated(declarations + query))
            .DoesNotContain("AS MATERIALIZED");
    }

    [Test]
    // A member of a value, as the length of a text, is written where it is read: it stays one term to order by.
    public async Task A_member_named_and_read_twice_is_written_where_it_is_read()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q() { from a in Article let n = a.title.Length; where n > 0 order by n "
                + "select distinct { v = a.title.Length } }"
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    // A named collection is read with the names it was named among, so none that comes later.
    [Arguments(
        "from a in Article let mine = (from t in a.tags where t.label == k select t.label); let k = \"x\"; "
            + "select { n = count(mine) }"
    )]
    [Arguments(
        "from a in Article let mine = (from t in a.tags where t.id == b.id select t.label); "
            + "join b in Article on b.id == a.id select { n = count(mine) }"
    )]
    public async Task A_named_query_reads_no_name_that_comes_later(string body)
    {
        var diagnostics = UnitRun.Diagnostics($"query q() {{ {body} }}");

        await Assert.That(diagnostics).IsNotEmpty();
    }

    [Test]
    // What a query selects is checked, though counting its rows reads none of it.
    [Arguments("from a in Article select { n = count(from t in a.tags select t.nope) }")]
    [Arguments("from a in Article where any(from t in a.tags select { x = t.nope }) select a")]
    [Arguments("from a in Article select { n = count(from t in a.tags select { t.id; t.nope }) }")]
    [Arguments("from a in Article where any(from t in a.tags select t { nope }) select a")]
    [Arguments("from a in Article let x = (from t in a.tags select t.nope); select a")]
    public async Task What_a_counted_query_selects_is_checked(string body)
    {
        var diagnostics = UnitRun.Diagnostics($"query q() {{ {body} }}");

        await Assert.That(diagnostics).IsNotEmpty();
    }

    [Test]
    // One name, one thing, in the query and in those inside it.
    [Arguments(
        "from a in Article select { n = count(from a in a.tags where a.label == \"x\") }",
        "ORM064"
    )]
    [Arguments(
        "from a in Article where any(from a in a.tags where a.label == \"x\") select a",
        "ORM064"
    )]
    [Arguments("from a in Article select { n = (from a in a.tags select a.label) }", "ORM064")]
    [Arguments("from a in Article let x = a.words + 1; let x = x * 2; select { n = x }", "ORM064")]
    [Arguments("from a in Article let a = 1; select a", "ORM064")]
    [Arguments("from a in Article join a in Tag on a.id == a.id select a", "ORM064")]
    [Arguments(
        "from a in Article let t = 1; where any(from t in a.tags where t.label == \"x\") select a",
        "ORM064"
    )]
    [Arguments(
        "from a in Article where any(from t in a.tags where any(from t in a.tags where t.label == \"x\")) select a",
        "ORM064"
    )]
    // No 'when' inside parentheses.
    [Arguments(
        "from a in Article select { n = (from t in a.tags where t.label == p when p select t.label) }",
        "ORM140"
    )]
    [Arguments(
        "from a in Article select { n = (from t in a.tags order by t.id take top when top select t.label) }",
        "ORM140"
    )]
    // '?.' on the row a collection is read from.
    [Arguments(
        "from a in Article left join b in Article on b.id == a.id select { n = count(b.tags) }",
        "ORM141"
    )]
    [Arguments("from a in Article select { n = count(a?.tags) }", "ORM142")]
    // A JsonText cannot be told apart from another one.
    [Arguments(
        "from a in Article select { n = (from d in Document select distinct d.text) }",
        "ORM143"
    )]
    [Arguments("from d in Document select distinct { t = d.text }", "ORM143")]
    public async Task A_name_or_a_form_is_refused(string body, string expected)
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Document { id: Uuid @primary; text: JsonText }\n"
                + $"query q(p: optional String, top: optional Int) {{ {body} }}"
        );

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith(expected);
    }

    [Test]
    public async Task A_collection_in_a_condition_is_answered_with_an_aggregate()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q() { from a in Article where a.tags select a }"
        );

        await Assert.That(diagnostics[0]).StartsWith("ORM065");
        await Assert.That(diagnostics[0]).Contains("any(a.tags)");
    }

    [Test]
    public async Task A_collection_of_the_optional_side_is_advised_with_its_conditional_access()
    {
        var diagnostics = UnitRun.Diagnostics(
            "query q() { from a in Article left join b in Article on b.id == a.id where b?.tags select a }"
        );

        await Assert.That(diagnostics[0]).StartsWith("ORM065");
        await Assert.That(diagnostics[0]).Contains("any(b?.tags)");
    }

    [Test]
    public async Task A_mutation_is_not_advised_to_read_a_collection()
    {
        var diagnostics = UnitRun.Diagnostics("mutation m() { delete Article a where a.tags }");

        await Assert.That(diagnostics[0]).StartsWith("ORM065");
        await Assert.That(diagnostics[0]).DoesNotContain("any(");
    }

    [Test]
    public async Task A_value_computed_once_is_read_again_after_a_page()
    {
        var sql = UnitRun.Generated(
            "query q() { from a in Article let x = a.words * 2; where any(from t in a.tags where a.words > x) order by a.id take 3 "
                + "select { p = x; q = (from t in a.tags where a.words > x select t.label) } }"
        );

        var postgres = sql.Split('\n').First(x => x.Contains("CROSS JOIN LATERAL (SELECT \""));
        var written = System.Text.RegularExpressions.Regex.Matches(postgres, "\"words\" \\* ");

        await Assert.That(written.Count).IsEqualTo(1);
    }

    // std::now() is an expression like any other, also where the planners rewrite what reads it.
    [Test]
    [Arguments("from a in Article let n = std::now(); where a.created < n select { x = n; y = n }")]
    [Arguments("from a in Article select { n = max(from t in a.tags select std::now()) }")]
    [Arguments(
        "from a in Article join t in Tag on t.article.id == a.id && a.created < std::now() select a"
    )]
    public async Task The_clock_of_the_database_is_read_through_names_and_collections(string body)
    {
        var diagnostics = UnitRun.Diagnostics($"query q() {{ {body} }}");

        await Assert.That(diagnostics).IsEmpty();
    }

    // A constant leaves its type no less when a 'let' or a query in parentheses holds it (ORM065).
    [Test]
    [Arguments("from a in Article let big = 2000000000; select { n = big + big }")]
    [Arguments("from a in Article let big = 2000000000; let twice = big * 2; select { n = twice }")]
    [Arguments(
        "from a in Article select { n = (from t in a.tags select 2000000000 + 2000000000) }"
    )]
    [Arguments(
        "from a in Article select { n = any(from t in a.tags let v = 2000000000; where v + v > 0) }"
    )]
    [Arguments("from a in Article let zero = 1 - 1; select { n = a.words / zero }")]
    public async Task A_named_constant_is_held_to_its_type(string body)
    {
        var diagnostics = UnitRun.Diagnostics($"query q() {{ {body} }}");

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM065");
    }

    // A text named by 'let' or selected by a query in parentheses is a String: it is never taken as a JSON document
    // unchecked.
    [Test]
    [Arguments("from a in Payload let j = \"{bad\"; where a.body == j select a", "ORM065")]
    [Arguments(
        "from a in Payload where any(from p in a.parts let v = \"{bad\"; where v == a.body) select a",
        "ORM065"
    )]
    [Arguments(
        "from a in Payload where any(from p in a.parts let v = a.body; where v == \"{bad\") select a",
        "ORM290"
    )]
    [Arguments(
        "from a in Payload where any(from p in a.parts where a.body == \"{bad\") select a",
        "ORM290"
    )]
    public async Task A_json_text_in_a_query_is_checked_or_refused(string body, string expected)
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Payload { id: Uuid @primary; body: Json; parts: Set<Part> } "
                + "entity Part { id: Uuid @primary; payload: Payload }\n"
                + $"query q() {{ {body} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(expected);
    }

    // The elements of a distinct list are told apart by every value of their shape, at any depth.
    [Test]
    [Arguments("from n in Note select { l = (from p in n.parts select distinct p { raw }) }")]
    [Arguments(
        "from n in Note select { l = (from p in n.parts select distinct p { note: { raw } }) }"
    )]
    [Arguments("from n in Note select { l = (from p in n.parts select distinct p { maybe }) }")]
    [Arguments("from n in Note select { l = (from p in n.parts select distinct p { doc }) }")]
    public async Task A_distinct_list_of_a_shape_with_a_json_text_is_refused(string body)
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Note { id: Uuid @primary; raw: JsonText; parts: Set<Part> } "
                + "scalar Document extending JsonText; "
                + "entity Part { id: Uuid @primary; note: Note; raw: JsonText; maybe: JsonText?; doc: Document }\n"
                + $"query q() {{ {body} }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM143");
    }

    [Test]
    public async Task A_distinct_shape_through_an_optional_reference_is_counted()
    {
        var diagnostics = UnitRun.Diagnostics(
            "entity Node { id: Uuid @primary; label: String; next: Node? }\n"
                + "query q() { from n in Node select { c = count(from m in Node select distinct m { next: { label } }) } }"
        );

        await Assert.That(diagnostics).IsEmpty();
    }
}
