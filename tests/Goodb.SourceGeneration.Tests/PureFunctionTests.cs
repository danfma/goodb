using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 111: what is held, tied to a row or refused only because a value may be another one the next time is not, where
/// every function of the database that it calls is <c>@pure</c>. What is held so that it is computed once stays so.
/// </summary>
public sealed class PureFunctionTests
{
    private const string Schema = """
        module app

        @pure
        function tax(amount: Int): Int = "tax"
        @pure function base_tax(): Int = "base_tax"
        function next(): Int = "next"
        function new_id(): Uuid = "gen_random_uuid"
        function twice(a: Int) { a + a }
        function pair(value: Uuid): Bool { value == value }
        function taxed(a: Int) { tax(a) + 1 }
        function numbered(a: Int) { a + next() }

        entity Sale { id: Int @primary; amount: Int; customer: Customer }
        entity Customer { id: Int @primary; sales: Set<Sale>(owner: customer) }
        """;

    [Test]
    [Arguments("tax(s.amount)", 2)]
    [Arguments("taxed(s.amount)", 2)]
    [Arguments("tax(s.amount) + tax(s.id)", 4)]
    public async Task A_named_query_that_is_read_twice_is_written_where_it_is_read(
        string call,
        int calls
    )
    {
        var sql = Query(
            $"let rows = (from s in Sale select {{ s.id; tax = {call} }}) from e in (rows also rows) select e"
        );

        await Assert.That(sql).DoesNotContain("MATERIALIZED");
        await Assert.That(Count(sql, "\"tax\"(")).IsEqualTo(calls);
    }

    [Test]
    [Arguments("next()")]
    [Arguments("numbered(s.amount)")]
    [Arguments("tax(s.amount) + next()")]
    [Arguments("tax(next())")]
    public async Task One_that_also_calls_another_function_is_held(string call)
    {
        var sql = Query(
            $"let rows = (from s in Sale select {{ s.id; tax = {call} }}) from e in (rows also rows) select e"
        );

        await Assert.That(sql).Contains("AS MATERIALIZED");
        await Assert.That(Count(sql, "\"next\"(")).IsEqualTo(1);
    }

    [Test]
    public async Task In_a_loop_its_rows_are_read_in_each_place()
    {
        var sql = Query(
            "from c in Customer let rows = (from o in c.sales select { o.id; tax = tax(o.amount) }) select { c.id; rows; n = count(rows) }"
        );

        await Assert.That(sql).DoesNotContain("unnest(");
        await Assert.That(sql).DoesNotContain("num_nulls(");
    }

    [Test]
    public async Task A_let_before_the_main_from_is_held_so_that_it_is_one_call()
    {
        var sql = Query("let t = tax(50) from s in Sale where s.amount == t select { s.id; t }");

        await Assert.That(sql).StartsWith("WITH \"$t\" AS MATERIALIZED (SELECT \"tax\"(");
        await Assert.That(Count(sql, "\"tax\"(")).IsEqualTo(1);
    }

    [Test]
    [Arguments("tax(50)", "\"tax\"(", 2)]
    [Arguments("base_tax() + 1", "\"base_tax\"(", 2)]
    public async Task In_a_view_it_is_written_in_each_place(string value, string call, int calls)
    {
        var sql = View($"let t = {value} from s in Sale select {{ s.id; t; rest = t - s.id }}");

        await Assert.That(sql).DoesNotContain("MATERIALIZED");
        await Assert.That(Count(sql, call)).IsEqualTo(calls);
    }

    [Test]
    public async Task In_a_view_one_that_calls_another_function_is_held() =>
        await Assert
            .That(View("let t = tax(next()) from s in Sale select { s.id; t; rest = t - s.id }"))
            .Contains("AS MATERIALIZED");

    [Test]
    public async Task In_parentheses_it_is_held_for_the_loop_around()
    {
        var sql = Query(
            "from c in Customer select { c.id; n = count(let t = tax(c.id) from o in c.sales where o.amount > t && o.id > t) }"
        );

        await Assert.That(Count(sql, "\"tax\"(")).IsEqualTo(1);
        await Assert.That(sql).Contains("LATERAL");
    }

    // The places that have none for what has to be computed once (107, FR-014).
    [Test]
    [Arguments(
        "query q() { from c in Customer select { c.id; n = c.id > 3 ? count(let t = CALL from o in Sale where o.id > t) : 0 } }"
    )]
    [Arguments(
        "mutation m() { delete Sale s where any(let t = CALL from o in Customer where o.id == s.id && o.id > t) }"
    )]
    public async Task Where_it_has_no_place_it_is_written_where_it_is_read(string unit)
    {
        await Assert.That(Said(unit.Replace("CALL", "tax(7)"))).IsEmpty();

        await Assert
            .That(Statements(unit.Replace("CALL", "tax(7)")))
            .Contains(x => x.Contains("\"tax\"("));

        var said = Said(unit.Replace("CALL", "tax(next())"));
        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(["ORM703"]);

        await Assert
            .That(said[0].Message)
            .EndsWith(
                "; or write '@pure' before 'function next', if it gives the same for the same arguments"
            );
    }

    [Test]
    [Arguments("base_tax()")]
    [Arguments("tax(7)")]
    public async Task A_let_of_no_row_is_held_and_not_tied(string value)
    {
        var sql = Query(
            $"from s in Sale let t = {value} where s.amount == t || s.id == t select {{ s.id }}"
        );

        await Assert.That(Count(sql, "tax\"(")).IsEqualTo(1);
        await Assert.That(sql).Contains("LATERAL");
        await Assert.That(sql).DoesNotContain("IS NULL OR");

        var tied = Query(
            "from s in Sale let t = tax(next()) where s.amount == t || s.id == t select { s.id }"
        );

        await Assert.That(tied).Contains("\"s\".\"id\" IS NULL OR TRUE");
    }

    [Test]
    [Arguments("select { s.id; v = twice(tax(s.amount)) }")]
    [Arguments("where twice(tax(s.amount)) > 4 select { s.id }")]
    [Arguments("order by twice(tax(s.amount)) select { s.id }")]
    [Arguments("select { s.id; v = twice(twice(tax(s.amount))) }", 4)]
    public async Task An_argument_that_a_body_reads_twice_is_written_in_each_place(
        string clauses,
        int calls = 2
    )
    {
        var sql = Query($"from s in Sale {clauses}");

        await Assert.That(sql).DoesNotContain("LATERAL");
        await Assert.That(Count(sql, "\"tax\"(")).IsEqualTo(calls);
    }

    // Each place that has none for what is computed once (103).
    [Test]
    [Arguments("query q() { from s in Sale select { v = s.id > 1 ? twice(CALL) : 0 } }")]
    [Arguments("query q() { from s in Sale where s.id > 1 && twice(CALL) > 4 select { s.id } }")]
    [Arguments(
        "query q() { from s in Sale join c in Customer on c.id == twice(CALL) select { s.id } }"
    )]
    [Arguments(
        "query q() { from c in Customer select { c.id; n = count(from s in Sale where s.id == twice(CALL)) } }"
    )]
    [Arguments("query q() { from s in Sale group s by n = twice(CALL) into g select { g.n } }")]
    [Arguments(
        "query q(least: Int?) { from s in Sale where twice(CALL) > least when least select { s.id } }"
    )]
    [Arguments("mutation m() { update Sale s where s.id == 1 set { s.amount = twice(CALL) } }")]
    [Arguments("mutation m() { delete Sale s where s.id == twice(CALL) }")]
    public async Task Each_place_of_ORM703_takes_one(string unit)
    {
        await Assert.That(Said(unit.Replace("CALL", "tax(s.id)"))).IsEmpty();

        var said = Said(unit.Replace("CALL", "tax(s.id + next())"));
        await Assert.That(said.Select(x => x.Id)).Contains("ORM703");

        await Assert
            .That(said.First(x => x.Id == "ORM703").Message)
            .EndsWith(
                "; or write '@pure' before 'function next', if it gives the same for the same arguments"
            );
    }

    // '@pure' says nothing of the rows that a value reads.
    [Test]
    public async Task What_reads_rows_too_is_refused_with_no_word_of_it()
    {
        var said = Said(
            "query q() { from s in Sale select { v = s.id > 1 ? twice(next() + count(from c in Customer)) : 0 } }"
        );

        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(["ORM703"]);
        await Assert.That(said[0].Message).DoesNotContain("@pure");
    }

    [Test]
    public async Task Rows_with_no_place_say_which_function_would_have_it()
    {
        const string unit =
            "query q() { from c in Customer group c by n = c.id into g let rows = (from o in Sale select { o.id; tag = CALL }) select { g.n; rows; again = rows } }";

        var said = Said(unit.Replace("CALL", "numbered(o.id)"));
        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(["ORM703"]);
        await Assert.That(said[0].Message).Contains("or write '@pure' before 'function next'");

        await Assert.That(Said(unit.Replace("CALL", "taxed(o.id)"))).IsEmpty();
    }

    private static string Query(string body) =>
        Statements($"query q() {{ {body} }}")
            .First(x => x.Contains("SELECT") && (x.Contains("tax\"(") || x.Contains("\"next\"(")));

    private static string View(string body) =>
        Statements($"view Taxes {{ {body} }}").First(x => x.Contains("tax\"("));

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    private static List<string> Statements(string units)
    {
        var result = Run(units);

        return result.Diagnostics.Length > 0
            ? throw new System.InvalidOperationException(string.Join("\n", result.Diagnostics))
            :
            [
                .. result
                    .GeneratedTrees.SelectMany(x => x.ToString().Split('\n'))
                    .Select(x => x.Trim()),
            ];
    }

    private static List<(string Id, string Message)> Said(string units) =>
        [.. Run(units).Diagnostics.Select(x => (x.Id, x.GetMessage(CultureInfo.InvariantCulture)))];

    private static GeneratorDriverRunResult Run(string units) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n\n{units}"))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
