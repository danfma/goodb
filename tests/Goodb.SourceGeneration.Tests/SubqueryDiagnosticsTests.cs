using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What is wrong with a <c>let</c>, a query in parentheses, an aggregate or a join (026).</summary>
public sealed class SubqueryDiagnosticsTests
{
    [Test]
    // Out of scope.
    [Arguments("from a in Article group a by a.title select a", "ORM140")]
    [Arguments("from a in Article traverse a.tags select a", "ORM140")]
    [Arguments("from a in Article from t in a.tags select a", "ORM140")]
    [Arguments("from x in ids select x", "ORM140")]
    [Arguments("from a in Article join t in a.tags on t.id == a.id select a", "ORM140")]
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
    [Arguments("from a in Article select { n = a.tags.Sum() }", "ORM143")]
    [Arguments("from a in Article select { n = a.tags.Sum(t => t.label) }", "ORM143")]
    [Arguments("from a in Article where a.tags.All() select a", "ORM143")]
    [Arguments("from a in Article select { n = a.tags.Count(1) }", "ORM143")]
    [Arguments("from a in Article select { n = (from t in a.tags select t) }", "ORM065")]
    [Arguments("from a in Article select { n = a.tags }", "ORM065")]
    [Arguments("from a in Article select { n = a.writer.Count() }", "ORM065")]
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
        "from a in Article select { n = (from t in a.tags order by t.id take 1 select distinct t.label).Count() }",
        "ORM144"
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
    [Arguments("update Article a where a.tags.Any() set { a.done = true }")]
    [Arguments("delete Article a where (from t in a.tags select t).Any()")]
    public async Task A_mutation_does_not_read_a_collection(string body)
    {
        var diagnostics = UnitRun.Diagnostics($"mutation m() {{ {body} }}");

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(diagnostics[0]).StartsWith("ORM140");
    }

    [Test]
    public async Task A_value_that_nothing_reads_is_not_written_and_is_still_checked()
    {
        var sql = UnitRun.Generated(
            "query q(n: Int) { from a in Article let x = a.words + n select a }"
        );

        await Assert.That(sql).DoesNotContain("\"words\" + ");

        var diagnostics = UnitRun.Diagnostics(
            "query q() { from a in Article let x = a.nothing select a }"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
    }

    [Test]
    public async Task A_value_read_twice_is_computed_once()
    {
        var sql = UnitRun.Generated(
            "query q() { from a in Article let x = a.words * 3 order by a.id select { p = x, q = x } }"
        );

        await Assert.That(sql).Contains("OFFSET 0) \"$x\"");
        await Assert.That(sql).Contains("AS MATERIALIZED");
    }
}
