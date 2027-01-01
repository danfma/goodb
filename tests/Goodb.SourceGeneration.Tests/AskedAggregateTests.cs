using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The SQL of an aggregate with <c>as</c> after it (#337).</summary>
public sealed class AskedAggregateTests
{
    [Test]
    [Arguments(
        "query q() { from a in Article group a by a.order into g select { g.order; n = count(g) as Long } }"
    )]
    [Arguments(
        "query q() { from a in Article group a by a.order into g select { g.order; n = (count(g)) as Long } }"
    )]
    [Arguments(
        "query q() { from a in Article group a by a.order into g let n = count(g) select { g.order; n = n as Long } }"
    )]
    [Arguments(
        "query q() { from a in Article group a by a.order into g order by g.order take 3 select { g.order; n = count(g) as Long } }"
    )]
    [Arguments(
        "query q() { from a in Article group a by a.order into g where count(g) as Long > 3 select { g.order } }"
    )]
    [Arguments(
        "query q() { from a in Article group a by a.order into g select { g.order; n = count(from a in g select distinct a.rating) as Long } }"
    )]
    [Arguments("query q() { select { n = count(from a in Article) as Long } }")]
    [Arguments("query q() { from a in Article select { a.id; n = count(a.tags) as Long } }")]
    [Arguments(
        "query q() { from a in Article group a by a.order into g select { g.order; n = sum(from a in g select a.words) as Long } }"
    )]
    [Arguments("query q() { select { n = sum(from a in Article select a.words) as Long } }")]
    [Arguments(
        "view Counted { from a in Article group a by a.order into g select { g.order; n = count(g) as Long } }"
    )]
    [Arguments(
        "query q() { from a in Article group a by a.order into g let n = count(g) as Long order by n take 3 select { g.order; n } }"
    )]
    public async Task It_does_not_go_through_an_integer(string unit)
    {
        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.CompileErrors(unit)).IsEmpty();

        var generated = UnitRun.Generated(unit);

        await Assert.That(generated).DoesNotContain("AS integer)").And.DoesNotContain("goodb_int(");
    }

    [Test]
    [Arguments("count(g)", "CAST(count(*) AS integer)")]
    [Arguments("sum(from a in g select a.words)", "AS integer)")]
    [Arguments("count(g) as Double", "CAST(CAST(count(*) AS integer) AS double precision)")]
    public async Task Another_type_is_computed_as_before(string value, string expected)
    {
        var generated = UnitRun.Generated(
            $"query q() {{ from a in Article group a by a.order into g select {{ g.order; n = {value} }} }}"
        );

        await Assert.That(generated).Contains(expected);
    }

    // It is no 'count(column)' of SQL, which leaves out the rows with no value.
    [Test]
    [Arguments("count(from x in g select x.rating)", "CAST(count(*) AS integer)")]
    [Arguments(
        "count(from x in g where x.rating is not null)",
        "CAST(count(*) FILTER (WHERE \"a\".\"rating\" IS NOT NULL) AS integer)"
    )]
    public async Task A_count_is_of_rows_whatever_they_select(string value, string expected)
    {
        await Assert.That(Grouped(value)).Contains(expected);
    }

    [Test]
    [Arguments("6.0 / average(from x in g select x.words)")]
    [Arguments("2.0 * average(from x in g select x.words)")]
    public async Task An_average_on_the_right_of_a_product_or_a_quotient_is_one_value(string value)
    {
        var generated = Grouped(value);

        await Assert.That(generated).Contains("$1 / (CAST(sum(").Or.Contains("$1 * (CAST(sum(");
    }

    [Test]
    [Arguments("average(from x in g select x.words)")]
    [Arguments("average(from x in g select x.words) / 2.0")]
    public async Task An_average_elsewhere_has_no_parentheses(string value)
    {
        var generated = Grouped(value);

        await Assert.That(generated).Contains("CAST(sum(").And.DoesNotContain("(CAST(sum(");
    }

    private static string Grouped(string value) =>
        UnitRun.Generated(
            $"query q() {{ from a in Article group a by a.order into g select {{ g.order; n = {value} }} }}"
        );

    [Test]
    public async Task Its_own_type_is_still_refused()
    {
        var said = UnitRun.DiagnosticIds(
            "query q() { from a in Article group a by a.order into g order by g.order take 3 select { g.order; n = count(g) as Int } }"
        );

        await Assert.That(said.Length).IsEqualTo(1);
    }
}
