using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 128 (#454): <c>also</c> between two queries, with no query written around them.</summary>
public sealed class QueryListTests
{
    private const string List =
        """from p in Payment select { p.day; p.amount; reason = null } also from r in Refund select { r.day; r.amount; r.reason }""";

    [Test]
    public async Task The_body_of_a_query_is_the_union_itself() =>
        await Assert
            .That(string.Join("\n", Statements($"query q() {{ {List} }}")))
            .IsEqualTo(
                """
SELECT "p"."day", "p"."amount", CAST(NULL AS text) AS "reason" FROM "app"."payment" "p" UNION ALL SELECT "r"."day", "r"."amount", "r"."reason" FROM "app"."refund" "r"
SELECT "p"."day", "p"."amount", NULL AS "reason" FROM "app.payment" "p" UNION ALL SELECT "r"."day", "r"."amount", "r"."reason" FROM "app.refund" "r"
"""
            );

    [Test]
    public async Task The_clauses_of_each_query_are_of_it_alone() =>
        await Assert
            .That(
                string.Join(
                    "\n",
                    Statements(
                        "query q() { from p in Payment order by p.day take 2 select { p.id } also from r in Refund order by r.day descending take 1 select { r.id } }"
                    )
                )
            )
            .IsEqualTo(
                """
SELECT "id" FROM (SELECT "p"."id" FROM "app"."payment" "p" ORDER BY "p"."day" ASC LIMIT 2) "__rows" UNION ALL SELECT "id" FROM (SELECT "r"."id" FROM "app"."refund" "r" ORDER BY "r"."day" DESC NULLS LAST LIMIT 1) "__rows"
SELECT "id" FROM (SELECT "p"."id" FROM "app.payment" "p" ORDER BY "p"."day" ASC LIMIT 2) "__rows" UNION ALL SELECT "id" FROM (SELECT "r"."id" FROM "app.refund" "r" ORDER BY "r"."day" DESC LIMIT 1) "__rows"
"""
            );

    [Test]
    [Arguments($"query q() {{ let a = ({List}); from e in a order by e.day select e }}")]
    [Arguments($"query q() {{ from e in (from x in ({List}) select x) select e }}")]
    [Arguments($"query q() {{ select count({List}) }}")]
    [Arguments($"query q() {{ select {{ n = count({List}); m = any({List}) }} }}")]
    [Arguments($"query q() {{ from h in Holder select {{ h.id; list = ({List}) }} }}")]
    [Arguments($"stream query q() {{ {List} }}")]
    [Arguments($"view v {{ {List} }} query q() {{ from x in v where x.amount > 1 select x }}")]
    [Arguments(
        $"query q() {{ {List} also from p in Payment select {{ p.day; p.amount; reason = null }} }}"
    )]
    [Arguments(
        "query q() { let least = 3; from p in Payment where p.id > least select { p.id } also from r in Refund select { r.id } }"
    )]
    [Arguments(
        "query q() { from p in Payment select { p.id } also let least = 3; from r in Refund where r.id > least select { r.id } }"
    )]
    [Arguments(
        "query q() { from p in Payment select { p.id }; also from r in Refund select { r.id }; }"
    )]
    [Arguments(
        "query q(a: Int) { from p in Payment where p.id == a select { p.id } also from r in Refund select { r.id } }"
    )]
    [Arguments(
        "query q(a: Int) { from p in Payment where p.id == a select { p.id } also from r in Refund where r.id == a select { r.id } }"
    )]
    [Arguments(
        "query q(d: Date? = null) { from p in Payment where p.day == d when d select { p.id } also from r in Refund where r.day == d when d select { r.id } }"
    )]
    [Arguments(
        "query q() { from p in Payment group p by p.holder.id into g select { g.id; n = count(g) } also from r in Refund select { r.id; n = 1 } }"
    )]
    [Arguments(
        "query q() { from p in Payment select distinct { p.amount } also from r in Refund select { r.amount } }"
    )]
    [Arguments(
        "query q() { let a = (from p in Payment select { p.id }); let b = (a also from r in Refund select { r.id }); from e in b select e }"
    )]
    [Arguments(
        "query q() { let a = (from p in Payment select { p.id }); let b = (a also a); from e in b select e }"
    )]
    [Arguments(
        "query q(rows: Int) { from p in Payment where p.id == rows select { p.id } also from r in Refund select { r.id } }"
    )]
    [Arguments(
        "query q() { from rows in Holder select { rows.id; n = count(from p in rows.payments select { p.id } also from p in Payment where p.id == rows.id select { p.id }) } }"
    )]
    [Arguments(
        $"@materialized view v {{ from p in Payment select {{ p.id; p.amount }} also from r in Refund select {{ r.id; amount = null }} rules {{ index(amount) }} }} query q() {{ from x in v select x }}"
    )]
    public async Task It_is_a_query_wherever_one_stands(string units)
    {
        await Assert.That(Messages(units)).IsEmpty();
        await Assert.That(Generate(units)).Contains(" UNION ALL ");
    }

    // A view says so of a query alone too. That of the whole list is the one of the query that reads the view.
    [Test]
    [Arguments(
        "from p in Payment select { p.id } also from r in Refund order by r.id select { r.id }",
        false
    )]
    [Arguments(
        "from p in Payment order by p.id select { p.id } also from r in Refund select { r.id }",
        false
    )]
    [Arguments(
        "from p in Payment select { p.id } also from r in Refund order by r.id take 2 select { r.id }",
        true
    )]
    public async Task An_order_that_nothing_keeps_is_refused_in_each_query_of_a_view(
        string body,
        bool isKept
    ) =>
        await Assert
            .That(string.Join(" ", DiagnosticIds($"view v {{ {body} }}")))
            .IsEqualTo(isKept ? "" : "ORM688");

    // What reads a query of a list takes its rows, as in the parentheses of 098.
    [Test]
    public async Task One_has_no_place_in_a_query_of_a_list()
    {
        const string one =
            "from p in Payment order by p.id take 1 select one { p.id } also from r in Refund select { r.id }";

        var alone = Messages($"query q() {{ {one} }}");

        await Assert.That(alone).IsNotEmpty();
        await Assert.That(alone[0]).Contains("'one' has no place here");
        await Assert
            .That(Messages($"query q() {{ from e in ({one}) select e }}"))
            .IsEquivalentTo(alone);
    }

    [Test]
    public async Task It_gives_the_rows_of_the_form_with_a_query_around_it()
    {
        var alone = Generate($"query q() {{ {List} }}");
        var around = Generate($"query q() {{ from e in ({List}) select e }}");

        // All that is written but the SQL: the record, its reader and the method.
        static List<string> WithoutSql(string source) =>
            [
                .. source
                    .Split('\n')
                    .Where(x =>
                        !x.Contains("SELECT", StringComparison.Ordinal)
                        && !x.Contains("query q()", StringComparison.Ordinal)
                    ),
            ];

        await Assert.That(alone).Contains("QResult");
        await Assert.That(WithoutSql(alone)).IsEquivalentTo(WithoutSql(around));
    }

    // Names are also words of it, and 'also' is one of none.
    [Test]
    [Arguments("query q() { from also in Payment select { also.id } }")]
    [Arguments("query q() { from also in Payment select also }")]
    [Arguments(
        "query q() { from also in Payment select also also from r in Refund select r }",
        "ORM687"
    )]
    [Arguments(
        "query q(also: Int) { from p in Payment where p.id == also select { also = p.id } }"
    )]
    [Arguments("query q() { from also in Payment select distinct also }")]
    [Arguments("query q() { from also in Payment take 1 select one also }")]
    [Arguments(
        "query q() { let a = (from also in Payment select distinct also); from h in Holder select { h.id } }"
    )]
    [Arguments(
        "query q() { from h in Holder select { h.id; list = (from also in h.payments select distinct also) } }"
    )]
    public async Task The_word_is_not_reserved(string unit, string? id = null)
    {
        // Whatever is said of the unit is said of it with another name too.
        var expected = id is null ? DiagnosticIds(unit.Replace("also", "word")) : [id];

        await Assert.That(DiagnosticIds(unit).Distinct()).IsEquivalentTo(expected.Distinct());
    }

    [Test]
    [Arguments(
        "from p in Payment select { p.id } also from r in Refund where r.id > 1",
        "ends with its own 'select'"
    )]
    [Arguments(
        "from p in Payment also from r in Refund select { r.id }",
        "ends with its own 'select'"
    )]
    [Arguments(
        "from p in Payment select { p.id } also (from r in Refund select { r.id })",
        "no parentheses of its own"
    )]
    [Arguments(
        "let a = (from r in Refund select { r.id }); from p in Payment select { p.id } also a",
        "is read in parentheses"
    )]
    [Arguments("from p in Payment select { p.id } also", "expected 'from'")]
    [Arguments("from e in (Payment also Refund) select e", "the name that a 'let' gave to a query")]
    [Arguments(
        "select count(from p in Payment select { p.id } also from r in Refund)",
        "ends with its own 'select'"
    )]
    public async Task What_is_no_query_of_a_list_is_told(string body, string message)
    {
        var messages = Messages($"query q() {{ {body} }}");

        await Assert.That(messages).IsNotEmpty();
        await Assert.That(messages[0]).Contains(message);
    }

    [Test]
    [Arguments(
        "from p in Payment select { p.holder } also from r in Refund select { r.id }",
        "ORM687"
    )]
    [Arguments(
        "from p in Payment select { p.id } also from r in Refund select { r.day }",
        "ORM686"
    )]
    [Arguments(
        "from p in Payment select { p.id } also from r in Refund select { r.id } into App.X",
        "ORM401"
    )]
    public async Task The_rules_of_098_are_those_of_a_list(string body, string id) =>
        await Assert.That(DiagnosticIds($"query q() {{ {body} }}").Distinct()).IsEquivalentTo([id]);

    [Test]
    [Arguments(
        "from e in (from p in Payment select { p.id }) also (from r in Refund select { r.id }) select e",
        "(from p in Payment select { p.id } also from r in Refund select { r.id })"
    )]
    [Arguments(
        "let a = (from p in Payment select { p.id }); from e in a also a select e",
        "(a also a)"
    )]
    [Arguments(
        "let a = (from p in Payment select { p.id }); from e in a also (from x in a also a select x) select e",
        "(a also from x in (a also a) select x)"
    )]
    public async Task The_form_with_parentheses_around_each_is_ORM105(string body, string text)
    {
        var diagnostics = Run($"query q() {{ {body} }}").Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id).Distinct()).IsEquivalentTo(["ORM105"]);

        await Assert
            .That(diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture)))
            .Contains(x => x.Contains($"write '{text}'"));
    }

    private static List<string> Statements(string units) =>
        [
            .. Generate(units)
                .Split('\n')
                .Where(x => x.Contains(" UNION ALL ", StringComparison.Ordinal))
                .Select(x => x.Trim())
                .Distinct(),
        ];

    private static string Generate(string units) =>
        string.Join("\n", Run(units).GeneratedTrees.Select(x => x.ToString()));

    private static List<string> Messages(string units) =>
        [.. Run(units).Diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))];

    private static List<string> DiagnosticIds(string units) =>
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
