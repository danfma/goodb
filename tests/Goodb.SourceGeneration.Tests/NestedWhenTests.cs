using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A <c>when</c> in the queries in parentheses of a query (102).</summary>
public sealed class NestedWhenTests
{
    private const string Parameters =
        "p: String? = null, q: String? = null, n: Int? = null, top: Int? = null";

    [Test]
    [Arguments("where any(from t in a.tags where t.label == p when p) select a")]
    [Arguments("where !any(from t in a.tags where t.label == p when p) select a")]
    [Arguments(
        "where all(from t in a.tags where t.label == p when p select t.label != \"x\") select a"
    )]
    [Arguments("where count(from t in a.tags where t.label == p when p) > 1 select a")]
    [Arguments(
        "where max(from b in Article where b.title == p when p select b.words) > a.words select a"
    )]
    [Arguments(
        "let n1 = count(from t in a.tags where t.label == p when p); where n1 > 1 && n1 < 9 select a"
    )]
    [Arguments(
        "let some = (from t in a.tags where t.label == p when p select t); where any(some) select { a.id; n = count(some) }"
    )]
    [Arguments("select { n = (from t in a.tags where t.label == p when p select t.label) }")]
    [Arguments("select { n = (from t in a.tags order by t.id take top when top select t.label) }")]
    [Arguments("select { n = (from t in a.tags order by t.id skip top when top select t.label) }")]
    [Arguments("order by count(from t in a.tags where t.label == p when p), a.id select a")]
    [Arguments(
        "join b in Article on b.id == a.id && any(from t in b.tags where t.label == p when p) select a"
    )]
    [Arguments(
        "group a by a.title into g where count(from x in g where x.words > n when n) > 1 select { g.title; n = 1 }"
    )]
    [Arguments(
        "group a by a.title into g select { g.title; s = sum(from x in g where x.words > n when n select x.words) }"
    )]
    public async Task A_filter_inside_parentheses_may_be_left_out(string body)
    {
        var unit = $"query q({Parameters}) {{ from a in Article {body} }}";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();
        await Assert.That(UnitRun.Generated(unit)).Contains("if (");
    }

    [Test]
    public async Task The_clause_inside_is_asked_for_what_it_needs_and_the_one_around_is_not()
    {
        var told = Told("where any(from t in a.tags where t.label == p) select a");

        await Assert.That(told).HasSingleItem();

        await Assert
            .That(told[0])
            .IsEqualTo(
                "ORM061 'p': Parameter 'p' may be missing, so the clause has to depend on it; write 'where t.label == p when p'"
            );
    }

    [Test]
    [Arguments("where any(from t in a.tags where t.label == p) when p select a")]
    [Arguments("where any(from t in a.tags where t.label == p when q) when p select a")]
    public async Task The_when_of_the_clause_around_counts_for_what_it_holds(string body)
    {
        await Assert.That(Told(body)).IsEmpty();
    }

    [Test]
    [Arguments(
        "where a.words == count(from b in Article where b.words > 1 select b.words + n) select a"
    )]
    [Arguments(
        "where a.words == max(from b in Article where b.words > 1 select b.words + n) select a"
    )]
    [Arguments(
        "where any(from b in Article where b.title == p when p select b.words + n) select a"
    )]
    public async Task What_the_query_selects_is_asked_of_the_clause_around(string body)
    {
        var told = Told(body);

        await Assert.That(told).HasSingleItem();
        await Assert.That(told[0]).StartsWith("ORM061 'n'").And.Contains(" when n'");
    }

    [Test]
    public async Task A_when_inside_names_a_parameter_that_may_be_missing()
    {
        var told = UnitRun.Diagnostics(
            "query q(p: String) { from a in Article where any(from t in a.tags where t.label == p when p) select a }"
        );

        await Assert.That(told).HasSingleItem();
        await Assert.That(told[0]).StartsWith("ORM069 'p'");
    }

    // A filter left out of a delete deletes more rows, so none is, however deep the query is (104).
    [Test]
    [Arguments("delete Article a where any(from t in a.tags where t.label == p when p)")]
    [Arguments(
        "delete Article a where a.words > 0 && !any(from t in a.tags where t.label == p when p)"
    )]
    [Arguments(
        "delete Article a where all(from t in a.tags where t.label == p when p select t.label != \"x\")"
    )]
    [Arguments("delete Article a where any(from t in a.tags order by t.id take n when n)")]
    [Arguments("delete Article a where any(from t in a.tags order by t.id skip n when n)")]
    [Arguments(
        "delete Article a where any(from t in a.tags where count(from b in Article where b.title == p when p) > t.article.words)"
    )]
    [Arguments(
        "update Article a where any(from t in a.tags where t.label == p when p) set { a.words = 1 }"
    )]
    public async Task A_write_leaves_no_filter_out_inside_parentheses(string write)
    {
        var unit = $"mutation m(p: String?, n: Int?) {{ {write} }}";
        var told = UnitRun.Diagnostics(unit);

        await Assert.That(told).HasSingleItem();

        await Assert
            .That(told[0])
            .StartsWith("ORM612 'when': 'when' is not allowed in a query in the 'where' of a")
            .And.Contains("would write more rows");

        await Assert
            .That(UnitRun.Generated(unit))
            .DoesNotContain("DELETE FROM")
            .And.DoesNotContain("UPDATE ");
    }

    private static string[] Told(string body) =>
        UnitRun.Diagnostics($"query q({Parameters}) {{ from a in Article {body} }}");
}
