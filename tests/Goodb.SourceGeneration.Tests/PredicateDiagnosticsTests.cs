using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Rejected expressions point at what is wrong and state the replacement (016, SC-005).</summary>
public sealed class PredicateDiagnosticsTests
{
    [Test]
    [Arguments("!a.done == @flag", "ORM001 '!':", "(!a) == b")]
    [Arguments("!@flag", "ORM001 '!':", "@flag == false")]
    [Arguments("a.editor == null", "ORM001 '==':", "is null")]
    [Arguments("a.editor != null", "ORM001 '!=':", "is not null")]
    [Arguments("a.done and a.done", "ORM020 'and':", "'&&'")]
    [Arguments("a.done or a.done", "ORM020 'or':", "'||'")]
    [Arguments("not a.done", "ORM020 'not':", "'!'")]
    [Arguments("a.words = @words", "ORM020 '=':", "'=='")]
    [Arguments("a.words == a.words == a.words", "ORM001 '==':", "parentheses")]
    [Arguments("a.words + 1 == @words", "ORM001 '+':", "arithmetic")]
    public async Task A_rejected_form_states_the_replacement(
        string predicate,
        string at,
        string replacement
    )
    {
        var diagnostics = Diagnose(predicate);

        await Assert.That(diagnostics[0]).StartsWith(at);
        await Assert.That(diagnostics[0]).Contains(replacement);
    }

    [Test]
    [Arguments("a.title == @words", "ORM065 '==':")]
    [Arguments("a.words == \"one\"", "ORM065 '\"one\"':")]
    [Arguments("a.words > 1.5", "ORM065 '1.5':")]
    [Arguments("a.words == 3000000000", "ORM065 '3000000000':")]
    [Arguments("a.created > \"2020-01-01\"", "ORM065 '\"2020-01-01\"':")]
    [Arguments("a.title || a.done", "ORM065 'a.title':")]
    [Arguments("!a.title", "ORM065 'a.title':")]
    [Arguments("a.done && @words", "ORM065 '@words':")]
    [Arguments("\"yes\"", "ORM065 '\"yes\"':")]
    [Arguments("a.writr.name == @title", "ORM011 'writr':")]
    [Arguments("a.writer.nam == @title", "ORM011 'nam':")]
    [Arguments("a.nothing is null", "ORM011 'nothing':")]
    [Arguments("a.writer == @title", "ORM065 'writer':")]
    [Arguments("a.tags.label == @title", "ORM065 'tags':")]
    [Arguments("x.words == @words", "ORM022 'x':")]
    [Arguments("id == @words", "ORM024 'id':")]
    public async Task A_type_or_name_error_is_located(string predicate, string at)
    {
        var diagnostics = Diagnose(predicate);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith(at);
    }

    [Test]
    public async Task A_misspelled_reference_is_called_unknown()
    {
        var diagnostics = Diagnose("a.writr.name == @title");

        await Assert.That(diagnostics[0]).Contains("unknown member 'writr' of entity 'Article'");
    }

    [Test]
    [Arguments("a.words >= 0")]
    [Arguments("a.words > -5 && a.price == 10 && a.price < 10.5 && a.rating >= 1")]
    [Arguments("a.words < a.price || a.rating == a.words")]
    [Arguments("a.done == true && a.done && !(a.done == false)")]
    [Arguments("(a.words == 1) == a.done")]
    [Arguments("a.editor.name is not null || a.writer.id is null")]
    public async Task Compatible_operands_are_accepted(string predicate)
    {
        await Assert.That(Diagnose(predicate)).IsEmpty();
    }

    [Test]
    public async Task A_composed_predicate_keeps_the_authored_grouping()
    {
        var generated = UnitRun.Generated(
            "query q(@title: String, @words: Int) { from a in Article where (a.title == @title || a.done) && !(a.words < @words) where a.done || a.words > @words select a }"
        );

        await Assert
            .That(generated)
            .Contains(
                "WHERE (\"title\" = $1 OR \"done\") AND NOT (\"words\" < $2) AND (\"done\" OR \"words\" > $3)"
            );
    }

    private static string[] Diagnose(string predicate) =>
        UnitRun.Diagnostics(
            $"query q(@title: String, @words: Int, @flag: Bool) {{ from a in Article where {predicate} select a }}"
        );
}
