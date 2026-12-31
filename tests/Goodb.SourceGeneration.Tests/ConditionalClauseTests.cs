using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What <c>where … when</c> rejects, and what it says (016, FR-012 and FR-013).</summary>
public sealed class ConditionalClauseTests
{
    [Test]
    [Arguments(
        "where a.title == t",
        "ORM061 't': Parameter 't' may be missing, so the clause has to depend on it; write 'where a.title == t when t'"
    )]
    [Arguments(
        "where a.title == t || a.words > w when t",
        "ORM061 'w': Parameter 'w' may be missing, so the clause has to depend on it; write 'where a.title == t || a.words > w when t && w'"
    )]
    [Arguments(
        "where a.writer.name == t when w",
        "ORM061 't': Parameter 't' may be missing, so the clause has to depend on it; write 'where a.writer.name == t when w && t'"
    )]
    public async Task An_unguarded_parameter_that_may_be_left_out_shows_the_clause_to_write(
        string where,
        string expected
    )
    {
        var diagnostics = Diagnose(where);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).IsEqualTo(expected);
    }

    [Test]
    [Arguments("where a.words == required when required", "ORM069 'required':")]
    [Arguments("where a.words == 1 when nothing", "ORM012 'nothing':")]
    [Arguments("where a.words == 1 when t || w", "ORM0")]
    [Arguments("where a.words == 1 when @t", "ORM060 '@t':")]
    public async Task A_when_takes_parameters_that_may_be_missing_joined_by_and(
        string where,
        string at
    )
    {
        var diagnostics = Diagnose(where);

        await Assert.That(diagnostics[0]).StartsWith(at);
    }

    [Test]
    [Arguments("mutation m(t: String? = null) { delete Article a where a.title == t when t }")]
    [Arguments("mutation m(t: String? = null) { delete Article a where a.words > 0 when t }")]
    public async Task A_write_takes_no_parameter_that_may_be_left_out(string unit)
    {
        await Assert.That(UnitRun.DiagnosticIds(unit)).Contains("ORM062");
        await Assert.That(UnitRun.Generated(unit)).DoesNotContain("DELETE FROM");
    }

    private static string[] Diagnose(string where) =>
        UnitRun.Diagnostics(
            $"query q(required: Int, t: String? = null, w: Int? = null) {{ from a in Article {where} select a }}"
        );
}
