using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A clause word after <c>in</c> is not taken for a parameter (026 FR-060).</summary>
public sealed class ClauseWordTests
{
    [Test]
    [Arguments("select")]
    [Arguments("where")]
    [Arguments("order")]
    [Arguments("skip")]
    [Arguments("take")]
    [Arguments("let")]
    [Arguments("join")]
    [Arguments("left")]
    public async Task Nothing_after_in_is_reported_where_it_is_missing(string word)
    {
        var diagnostics = UnitRun.Diagnostics(
            $$"""
            query q() {
              from a in Article
              where a.words in
              {{word}} a
            }
            """
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"ORM001 '{word}':");
        await Assert.That(diagnostics[0]).Contains("'in' takes a list");
    }

    [Test]
    [Arguments("select")]
    [Arguments("where")]
    [Arguments("take")]
    [Arguments("let")]
    [Arguments("join")]
    [Arguments("order")]
    public async Task A_declared_parameter_keeps_a_clause_word_as_its_name(string word)
    {
        var diagnostics = UnitRun.DiagnosticIds(
            $"query q({word}: List<Int>) {{ from a in Article where a.words in {word} select a }}"
        );

        await Assert.That(diagnostics).IsEmpty();
    }
}
