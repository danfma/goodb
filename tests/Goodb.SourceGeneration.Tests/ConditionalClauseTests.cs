using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What <c>where … when</c> rejects, and what it says (016, FR-012 and FR-013).</summary>
public sealed class ConditionalClauseTests
{
    [Test]
    [Arguments(
        "where a.title == @t",
        "ORM044 '@t': Parameter '@t' is optional, so the clause has to depend on it; write 'where a.title == @t when @t'"
    )]
    [Arguments(
        "where a.title == @t || a.words > @w when @t",
        "ORM044 '@w': Parameter '@w' is optional, so the clause has to depend on it; write 'where a.title == @t || a.words > @w when @t && @w'"
    )]
    [Arguments(
        "where a.writer.name == @t when @w",
        "ORM044 '@t': Parameter '@t' is optional, so the clause has to depend on it; write 'where a.writer.name == @t when @w && @t'"
    )]
    public async Task An_unguarded_optional_parameter_shows_the_clause_to_write(
        string where,
        string expected
    )
    {
        var diagnostics = Diagnose(where);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).IsEqualTo(expected);
    }

    [Test]
    [Arguments("where a.words == @required when @required", "ORM052 '@required':")]
    [Arguments("where a.words == 1 when @nothing", "ORM052 '@nothing':")]
    [Arguments("where a.words == 1 when @t || @w", "ORM0")]
    [Arguments("where a.words == 1 when t", "ORM0")]
    public async Task A_when_takes_optional_parameters_joined_by_and(string where, string at)
    {
        var diagnostics = Diagnose(where);

        await Assert.That(diagnostics[0]).StartsWith(at);
    }

    [Test]
    [Arguments("mutation m(@t: optional String) { delete Article a where a.title == @t when @t }")]
    [Arguments("mutation m(@t: optional String) { delete Article a where a.words > 0 when @t }")]
    public async Task A_write_takes_no_optional_parameter(string unit)
    {
        await Assert.That(UnitRun.DiagnosticIds(unit)).Contains("ORM045");
        await Assert.That(UnitRun.Generated(unit)).DoesNotContain("DELETE FROM");
    }

    private static string[] Diagnose(string where) =>
        UnitRun.Diagnostics(
            $"query q(@required: Int, @t: optional String, @w: optional Int) {{ from a in Article {where} select a }}"
        );
}
