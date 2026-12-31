using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 098 (#136): one list from several queries, as SQL and as C#.</summary>
public sealed class CombinedQueriesTests
{
    private const string Payments =
        """(from p in Payment select { p.day; p.amount; kind = "payment"; reason = null })""";

    private const string Refunds =
        """(from r in Refund select { r.day; r.amount; kind = "refund"; r.reason })""";

    [Test]
    public async Task Two_queries_are_one_source()
    {
        var statements = Statements(
            $"query q() {{ from e in {Payments} also {Refunds} order by e.day descending take 20 select e }}"
        );

        await Assert
            .That(string.Join("\n", statements))
            .IsEqualTo(
                """
SELECT "e"."day", "e"."amount", "e"."kind", "e"."reason" FROM (SELECT "p"."day", "p"."amount", $1::text AS "kind", CAST(NULL AS text) AS "reason" FROM "app"."payment" "p" UNION ALL SELECT "r"."day", "r"."amount", $2::text AS "kind", "r"."reason" FROM "app"."refund" "r") "e" ORDER BY "e"."day" DESC NULLS LAST LIMIT 20
SELECT "e"."day", "e"."amount", "e"."kind", "e"."reason" FROM (SELECT "p"."day", "p"."amount", @p1 AS "kind", NULL AS "reason" FROM "app.payment" "p" UNION ALL SELECT "r"."day", "r"."amount", @p2 AS "kind", "r"."reason" FROM "app.refund" "r") "e" ORDER BY "e"."day" DESC LIMIT 20
"""
            );
    }

    [Test]
    public async Task A_query_with_an_order_is_a_table_of_its_own()
    {
        var statements = Statements(
            "query q() { from e in (from p in Payment order by p.day take 2 select { p.id; p.amount }) also (from h in Holder select { h.id; amount = null }) select distinct e }"
        );

        await Assert
            .That(string.Join("\n", statements))
            .IsEqualTo(
                """
SELECT DISTINCT "e"."id", "e"."amount" FROM (SELECT "id", "amount" FROM (SELECT "p"."id", "p"."amount" FROM "app"."payment" "p" ORDER BY "p"."day" ASC LIMIT 2) "__rows" UNION ALL SELECT "h"."id", CAST(NULL AS numeric) AS "amount" FROM "app"."holder" "h") "e"
SELECT DISTINCT "e"."id", "e"."amount" COLLATE goodb_decimal FROM (SELECT "id", "amount" FROM (SELECT "p"."id", "p"."amount" FROM "app.payment" "p" ORDER BY "p"."day" ASC LIMIT 2) "__rows" UNION ALL SELECT "h"."id", NULL AS "amount" FROM "app.holder" "h") "e"
"""
            );
    }

    [Test]
    public async Task One_query_alone_needs_no_union()
    {
        var statements = Statements(
            "query q() { from e in (from p in Payment select { p.id; one = 1 }) where e.id > 3 select { e.one } }"
        );

        await Assert
            .That(string.Join("\n", statements))
            .IsEqualTo(
                """
SELECT "e"."one" FROM (SELECT "p"."id", $1::integer AS "one" FROM "app"."payment" "p") "e" WHERE "e"."id" > $2
SELECT "e"."one" FROM (SELECT "p"."id", @p1 AS "one" FROM "app.payment" "p") "e" WHERE "e"."id" > @p2
"""
            );
    }

    [Test]
    public async Task A_let_before_from_gives_the_same_statement()
    {
        var written = Statements(
            $"query q() {{ from e in {Payments} also {Refunds} order by e.day select e }}"
        );

        var named = Statements(
            $"query q() {{ let a = {Payments}; let b = {Refunds}; from e in a also b order by e.day select e }}"
        );

        await Assert.That(written).IsNotEmpty();
        await Assert.That(string.Join("\n", named)).IsEqualTo(string.Join("\n", written));
    }

    // The value becomes one of the type of the member in the block of the groups, and the block around only reads it.
    [Test]
    public async Task A_count_of_groups_that_are_sealed_is_converted_inside()
    {
        var statements = Statements(
            "query q() { from e in (from p in Payment group p by p.holder.id into g where sum(from x in g select x.amount) > 1 select { v = count(g) }) also (from p in Payment select { v = p.amount }) select e }"
        );

        await Assert
            .That(string.Join("\n", statements))
            .Contains(
                "SELECT \"p\".\"__gs0\" AS \"v\" FROM (SELECT CAST(count(*) AS TEXT) AS \"__gs0\""
            );
    }

    [Test]
    [Arguments("query q() { from e in (from p in Payment select { p.id }) select e }")]
    [Arguments(
        "query q() { from e in (from p in Payment select { p.id }) also (from r in Refund select { r.id }) select distinct e }"
    )]
    [Arguments(
        "query q() { select count(from e in (from p in Payment select { p.id }) also (from r in Refund select { r.id })) }"
    )]
    [Arguments(
        "query q() { let a = (from p in Payment select { p.id }); from r in Refund where count(from x in a where x.id == r.id) > 0 select { r.id } }"
    )]
    [Arguments(
        "stream query q() { from e in (from p in Payment select { p.id }) also (from r in Refund select { r.id }) select e }"
    )]
    [Arguments(
        "query q(also: Int) { from also in Payment where also.id == also select { also.id } }"
    )]
    [Arguments(
        "query q() { from e in (from also in Payment select { also = also.id }) also (from r in Refund select { also = r.id }) select { e.also } }"
    )]
    public async Task It_is_accepted_where_a_source_is(string unit)
    {
        // A parameter and a row of one name are refused as before; the word itself is free.
        var expected = unit.Contains("q(also: Int)")
            ? DiagnosticIds(unit.Replace("also", "word"))
            : [];

        await Assert.That(DiagnosticIds(unit)).IsEquivalentTo(expected);
    }

    [Test]
    [Arguments("{ r.day }", "'amount = null'")]
    [Arguments("{ r.day; amount = r.reason }", "'amount' is ")]
    [Arguments("{ r.day; amount = r.day }", "'amount' is ")]
    [Arguments("{ r.day; r.amount; r.reason }", "'reason = null'")]
    public async Task Members_that_do_not_match_are_ORM686(string selected, string message)
    {
        var diagnostics = Run(
            $"query q() {{ from e in (from p in Payment select {{ p.day; p.amount }}) also (from r in Refund select {selected}) select e }}"
        ).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo(["ORM686"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(message);
    }

    [Test]
    [Arguments("(from p in Payment select { p.id; x = null })")]
    [Arguments(
        "(from p in Payment select { p.id; x = null }) also (from r in Refund select { r.id; x = null })"
    )]
    public async Task A_member_that_is_null_everywhere_is_ORM686(string source) =>
        await Assert
            .That(DiagnosticIds($"query q() {{ from e in {source} select e }}"))
            .IsEquivalentTo(["ORM686"]);

    [Test]
    [Arguments("from h in Holder select { h.id; h.payments }")]
    [Arguments("from h in Holder select h { id; payments: { id } }")]
    [Arguments("from p in Payment select p")]
    [Arguments("from p in Payment select p.id")]
    [Arguments("from p in Payment select { p.holder }")]
    public async Task What_is_no_named_value_is_ORM687(string query) =>
        await Assert
            .That(DiagnosticIds($"query q() {{ from e in ({query}) select e }}"))
            .IsEquivalentTo(["ORM687"]);

    [Test]
    public async Task Rows_of_several_queries_are_not_locked()
    {
        var around = DiagnosticIds(
            $"query q() {{ from e in {Payments} also {Refunds} for update select e }}"
        );

        var inside = DiagnosticIds(
            "query q() { from e in (from p in Payment for update select { p.id }) select e }"
        );

        await Assert.That(around).IsEquivalentTo(["ORM491"]);
        await Assert.That(inside).IsEquivalentTo(["ORM492"]);
    }

    [Test]
    [Arguments(
        "query q() { from e in Payment also Refund select e }",
        "joins queries in parentheses"
    )]
    [Arguments(
        "query q() { let n = 1; from p in Payment select p }",
        "only names a query in parentheses"
    )]
    [Arguments("query q() { from p in Payment select { x = null } }", "'null'")]
    public async Task What_is_no_query_in_parentheses_is_refused(string unit, string message)
    {
        var diagnostics = Run(unit).Diagnostics;

        await Assert.That(diagnostics).IsNotEmpty();

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(message);
    }

    // The 'when' of a named query is its own, however the name is read.
    [Test]
    [Arguments("from e in a also a select e")]
    [Arguments("from h in Holder select { h.id; n = count(a) }")]
    [Arguments("from h in Holder select { h.id; n = count(from e in a also a) }")]
    [Arguments(
        "from h in Holder where count(from e in a also a where e.id == h.id) > 0 select { h.id }"
    )]
    [Arguments(
        "from h in Holder where any(from e in (from x in a select x) also a where e.id == h.id) order by h.id select { h.id }"
    )]
    public async Task A_when_of_a_named_query_is_not_asked_of_what_reads_it(string body) =>
        await Assert
            .That(
                DiagnosticIds(
                    $"query q(d: optional Date) {{ let a = (from p in Payment where p.day == d when d select {{ p.id }}); {body} }}"
                )
            )
            .IsEmpty();

    [Test]
    [Arguments("count(from x in b where x.id > 0)")]
    [Arguments("sum(from x in b select x.id)")]
    [Arguments("any(from x in b where x.id > 0)")]
    public async Task An_aggregate_reads_the_rows_of_a_named_list(string value) =>
        await Assert
            .That(
                DiagnosticIds(
                    $"query q() {{ let b = (from e in (from p in Payment select {{ p.id }}) also (from r in Refund select {{ r.id }}) select e) select {{ n = {value} }} }}"
                )
            )
            .IsEmpty();

    [Test]
    [Arguments("x = 1", "x = \"a\"")]
    [Arguments("x = \"a\"", "x = 1")]
    [Arguments("x = true", "x = 1")]
    [Arguments("x = 1", "x = true")]
    public async Task Two_literals_of_different_types_are_ORM686_in_either_order(
        string first,
        string second
    ) =>
        await Assert
            .That(
                DiagnosticIds(
                    $"query q() {{ from e in (from p in Payment select {{ {first} }}) also (from r in Refund select {{ {second} }}) select e }}"
                )
            )
            .IsEquivalentTo(["ORM686"]);

    // 'h' is no name where 'a' is declared, whatever it is where 'a' is read.
    [Test]
    [Arguments("n = any(a)")]
    [Arguments("n = count(from e in a also a)")]
    [Arguments("n = count(from e in a)")]
    [Arguments("n = (from e in a also a select e)")]
    public async Task A_named_query_reads_no_name_of_the_place_that_reads_it(string member) =>
        await Assert
            .That(
                DiagnosticIds(
                        $"query q() {{ let a = (from p in Payment where p.holder.id == h.id select {{ p.id }}); from h in Holder select {{ h.id; {member} }} }}"
                    )
                    .Distinct()
            )
            .IsEquivalentTo(["ORM022"]);

    [Test]
    [Arguments("n = count(from e in a also b)")]
    [Arguments("n = count(from e in c also b)")]
    [Arguments("n = count(a); m = count(from e in a also b)")]
    [Arguments("n = any(from e in a also b); m = any(a)")]
    public async Task A_null_of_a_named_query_takes_its_type_where_it_is_read(string member) =>
        await Assert
            .That(
                DiagnosticIds(
                    $"query q() {{ from h in Holder let a = (from p in h.payments select {{ p.id; reason = null }}); let c = a; let b = (from r in Refund select {{ r.id; r.reason }}) select {{ key = h.id; {member} }} }}"
                )
            )
            .IsEmpty();

    [Test]
    [Arguments("(from p in Payment select { p.id; p.amount })")]
    [Arguments(
        "(from e in (from p in Payment select { p.amount }) also (from r in Refund select { r.amount }) select e)"
    )]
    public async Task The_short_form_of_an_aggregate_reads_a_named_query_as_the_long_one_does(
        string named
    )
    {
        string[] Of(string value) =>
            [
                .. Statements(
                        $"query q() {{ let late = {named}; let other = late; select {{ n = {value} }} }}"
                    )
                    .Select(x => x.Replace("\"x\"", "\"each\"")),
            ];

        var longForm = Of("sum(from x in late select x.amount)");

        await Assert.That(longForm).IsNotEmpty();
        await Assert.That(Of("sum(late.each.amount)")).IsEquivalentTo(longForm);
        await Assert.That(Of("sum(other.each.amount)")).IsEquivalentTo(longForm);
    }

    // A text that is half written may name what is not there yet, and the compiler goes on.
    [Test]
    [Arguments("let a = a select { n = count(from x in a) }")]
    [Arguments("let a = b; let b = a select { n = count(from x in a) }")]
    [Arguments("let a = b; let b = a select { n = count(from x in b also a) }")]
    [Arguments("let a = b; let b = a select { n = (from x in a select { x.id }) }")]
    public async Task A_let_that_names_itself_is_refused(string clauses) =>
        await Assert
            .That(DiagnosticIds($"query q() {{ from h in Holder {clauses} }}"))
            .IsNotEmpty();

    // What reads it is not read either, so nobody but this check would say what is wrong with it.
    [Test]
    [Arguments("let a = (from p in Payment where p.nothing > 0 && count(a) > 0 select { p.id })")]
    [Arguments(
        "let a = (from p in Payment where p.nothing > 0 select { p.id }); let b = (from x in a select { x.id })"
    )]
    public async Task A_named_query_that_only_unread_ones_read_is_checked(string named) =>
        await Assert
            .That(DiagnosticIds($"query q() {{ {named}; from h in Holder select {{ h.id }} }}"))
            .Contains("ORM011");

    // A name that the query it stands for has too leads nowhere.
    [Test]
    public async Task A_query_that_selects_its_own_name_is_refused() =>
        await Assert
            .That(
                DiagnosticIds(
                    "query q() { let b = (from h in Holder select { h.id; again = b }); from h in Holder select { h.id; list = b } }"
                )
            )
            .IsNotEmpty();

    // Nothing gives it a type: no query is beside the one that has it.
    [Test]
    [Arguments("n = count(a)")]
    [Arguments("n = any(a)")]
    [Arguments("n = count(c)")]
    [Arguments("n = count(a); m = any(a)")]
    [Arguments("n = count(from e in a)")]
    [Arguments("h.id")]
    public async Task A_null_of_a_named_query_that_no_other_query_types_is_ORM686(string member)
    {
        const string Named = "(from p in Payment select { p.id; reason = null })";

        var after = DiagnosticIds(
            $"query q() {{ from h in Holder let a = {Named}; let c = a; select {{ key = h.id; {member} }} }}"
        );

        var before = DiagnosticIds(
            $"query q() {{ let a = {Named}; let c = (from e in a select e); from h in Holder select {{ key = h.id; {member} }} }}"
        );

        await Assert.That(after).IsEquivalentTo(["ORM686"]);
        await Assert.That(before.Distinct()).IsEquivalentTo(["ORM686"]);
    }

    [Test]
    [Arguments("n = count(a)")]
    [Arguments("n = 1")]
    public async Task Nothing_types_the_null_of_a_named_query_without_from(string member) =>
        await Assert
            .That(
                DiagnosticIds(
                    $"query q() {{ let a = (from p in Payment select {{ p.id; reason = null }}) select {{ {member} }} }}"
                )
            )
            .IsEquivalentTo(["ORM686"]);

    [Test]
    public async Task An_optional_value_of_a_query_in_place_is_still_asked_for() =>
        await Assert
            .That(
                DiagnosticIds(
                    "query q(d: optional Date) { from h in Holder select { h.id; n = count(from e in (from p in Payment where p.day == d select { p.id })) } }"
                )
            )
            .IsNotEmpty();

    // Each name is read as the query that it names, which would double with every 'let'.
    [Test]
    [Timeout(20_000)]
    [Arguments(
        "from e in {0} also {0} also {0} also {0} also {0} also {0} also {0} also {0} select e"
    )]
    [Arguments(
        "from p in Payment select {{ id = count(from e in {0} also {0} also {0} also {0} also {0} also {0} also {0} also {0}) }}"
    )]
    public async Task Names_of_names_are_refused_before_they_multiply(
        string query,
        CancellationToken cancellationToken
    )
    {
        var lets = Enumerable
            .Range(1, 9)
            .Select(x =>
                $"let q{x} = ({string.Format(CultureInfo.InvariantCulture, query, $"q{x - 1}")});"
            );

        var unit =
            $"query q() {{ let q0 = (from p in Payment select {{ p.id }}); {string.Join(" ", lets)} from e in q9 select e }}";

        var diagnostics = await Task.Run(() => Run(unit).Diagnostics, cancellationToken);

        await Assert.That(diagnostics).IsNotEmpty();

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("at most 256");
    }

    [Test]
    public async Task A_source_has_at_most_64_queries()
    {
        static string Unit(int count) =>
            $"query q() {{ from e in {string.Join(" also ", Enumerable.Repeat("(from p in Payment select { p.id })", count))} select e }}";

        await Assert.That(DiagnosticIds(Unit(64))).IsEmpty();
        await Assert.That(DiagnosticIds(Unit(65))).IsNotEmpty();
    }

    // The refusal is that of any aggregate in a mutation. When one is taken there some day, what such a source deletes or
    // changes has to be run on both databases first.
    [Test]
    [Arguments("delete Holder h", "", "DELETE FROM")]
    [Arguments("update Payment h", "set { h.amount = 0 }", "UPDATE ")]
    public async Task A_mutation_takes_no_aggregate_of_several_queries(
        string head,
        string tail,
        string sql
    )
    {
        const string Source =
            "from e in (from p in Payment select { p.id }) also (from r in Refund select { r.id })";

        var plain = Generate($"mutation m() {{ {head} where h.id == 1 {tail} }}");

        var refused = Run(
            $"mutation m() {{ {head} where any({Source} where e.id == h.id) {tail} }}"
        );

        var generated = string.Join("\n", refused.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(DiagnosticIds($"query q() {{ {Source} select e }}")).IsEmpty();
        await Assert.That(refused.Diagnostics[0].Id).IsEqualTo("ORM612");
        await Assert.That(plain).Contains(sql).And.Contains("> M(");
        await Assert.That(generated).DoesNotContain(sql).And.DoesNotContain("> M(");
    }

    private static List<string> Statements(string units) =>
        [
            .. Generate(units)
                .Split('\n')
                .Where(x => x.Contains("FROM (", StringComparison.Ordinal))
                .Select(x => x.Trim())
                .Distinct(),
        ];

    private static string Generate(string units)
    {
        var result = Run(units);

        if (result.Diagnostics.Length > 0)
        {
            throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        }

        return string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));
    }

    private static string[] DiagnosticIds(string units) =>
        [.. Run(units).Diagnostics.Select(x => x.Id)];

    private static GeneratorDriverRunResult Run(string units) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $$"""
                    module app

                    entity Holder {
                      id: Int @primary
                      payments: Set<Payment>(owner: holder)
                    }

                    entity Payment {
                      id: Int @primary
                      holder: Holder
                      day: Date
                      amount: Decimal
                    }

                    entity Refund {
                      id: Int @primary
                      day: Date?
                      amount: Decimal?
                      reason: String?
                    }

                    {{units}}
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
