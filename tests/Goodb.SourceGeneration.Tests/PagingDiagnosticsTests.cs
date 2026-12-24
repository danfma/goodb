using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What <c>skip</c> and <c>take</c> accept (016, FR-014 and FR-015).</summary>
public sealed class PagingDiagnosticsTests
{
    [Test]
    [Arguments("order by a.title skip -1", "ORM068 '-1':")]
    [Arguments("order by a.title take -5", "ORM068 '-5':")]
    [Arguments("order by a.title take @t", "ORM065 '@t':")]
    [Arguments("order by a.title take @n", "ORM061 '@n':")]
    [Arguments("order by a.title skip @n when @n take @n", "ORM061 '@n':")]
    [Arguments("order by a.title take @missing", "ORM012 '@missing':")]
    [Arguments("order by a.title take 1.5", "ORM0")]
    [Arguments("order by a.title take a.words", "ORM0")]
    [Arguments("order by a.title take 1 skip 1", "ORM0")]
    [Arguments("take 1 order by a.title", "ORM0")]
    public async Task A_window_the_query_cannot_honor_is_an_error(string clauses, string at)
    {
        var diagnostics = Diagnose(clauses);

        await Assert.That(diagnostics[0]).StartsWith(at);
    }

    [Test]
    public async Task The_unguarded_window_shows_the_clause_to_write()
    {
        var diagnostics = Diagnose("order by a.title take @n");

        await Assert.That(diagnostics[0]).Contains("write 'take @n when @n'");
    }

    [Test]
    [Arguments("skip 1")]
    [Arguments("take 1")]
    public async Task A_window_without_an_order_is_a_warning_and_still_builds(string clauses)
    {
        var unit = Unit(clauses);

        await Assert.That(UnitRun.DiagnosticIds(unit)).IsEquivalentTo(["ORM067"]);
        await Assert.That(UnitRun.Generated(unit)).Contains("SELECT ");
    }

    private static string[] Diagnose(string clauses) => UnitRun.Diagnostics(Unit(clauses));

    private static string Unit(string clauses) =>
        $"query q(@t: String, @n: optional Int) {{ from a in Article {clauses} select a }}";
}
