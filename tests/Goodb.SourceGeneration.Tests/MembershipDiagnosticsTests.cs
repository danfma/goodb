using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What <c>in</c>, <c>not in</c> and list parameters reject (016, FR-009).</summary>
public sealed class MembershipDiagnosticsTests
{
    [Test]
    [Arguments("a.words in [\"one\"]", "ORM065 '\"one\"':")]
    [Arguments("a.words in titles", "ORM058 'titles':")]
    [Arguments("a.words in words", "ORM065 'words':")]
    [Arguments("a.words == numbers", "ORM065 'numbers':")]
    [Arguments("numbers is null", "ORM065")]
    [Arguments("a.words in (1, 2)", "ORM0")]
    [Arguments("a.words in [1,]", "ORM0")]
    [Arguments("a.words in [a.words]", "ORM0")]
    [Arguments("a.words in a.words", "ORM0")]
    [Arguments("a.words in [null]", "ORM0")]
    [Arguments("!a.done in [true]", "ORM0")]
    [Arguments("a.words not [1]", "ORM0")]
    public async Task A_membership_that_cannot_be_typed_is_an_error(string predicate, string at)
    {
        var diagnostics = Diagnose(predicate);

        await Assert.That(diagnostics[0]).StartsWith(at);
    }

    // The completion stops at an item that is no literal; a build reads it and says what is wrong with it (039).
    [Test]
    public async Task A_removed_form_in_a_list_is_told_with_its_replacement()
    {
        var diagnostics = Diagnose("a.words in [app::x]");

        await Assert.That(diagnostics[0]).StartsWith("ORM105");
        await Assert.That(diagnostics[0]).Contains("'app::x' was removed; write 'app.x'");
    }

    [Test]
    public async Task A_call_in_a_list_of_a_check_is_told_with_its_reason()
    {
        var diagnostics = UnitRun.SchemaDiagnostics(
            "entity P { id: Uuid @primary; x: Int @check(x in [f(1)]); }"
        );

        await Assert.That(diagnostics[0]).StartsWith("ORM374");
    }

    [Test]
    [Arguments("a.words in [1, 2, -3]")]
    [Arguments("a.words not in [] && a.words in numbers")]
    [Arguments("a.title in titles || a.writer.name not in titles")]
    public async Task Compatible_lists_are_accepted(string predicate)
    {
        await Assert.That(Diagnose(predicate)).IsEmpty();
    }

    [Test]
    [Arguments("mutation m(ids: List<Int>) { insert Article a { a.words = ids } }")]
    [Arguments("query q(ids: List<Int>) { from a in Article order by a.title take ids select a }")]
    public async Task A_list_is_only_the_right_side_of_in(string unit)
    {
        await Assert.That(UnitRun.DiagnosticIds(unit)).Contains("ORM065");
    }

    [Test]
    public async Task The_statement_does_not_depend_on_the_length_of_a_list()
    {
        var generated = UnitRun.Generated(
            "query q(ids: List<Int>) { from a in Article where a.words in ids select a }"
        );

        await Assert.That(generated).Contains("\"words\" = ANY($1)");
        await Assert.That(generated).Contains("\"words\" IN (SELECT value FROM json_each(@p1))");
        await Assert.That(generated).Contains("IReadOnlyList<int> ids");
        await Assert.That(generated).Contains("__writer.WriteList(1, ids);");
    }

    private static string[] Diagnose(string predicate) =>
        UnitRun.Diagnostics(
            $"query q(words: Int, numbers: List<Int>, titles: List<String>) {{ from a in Article where {predicate} select a }}"
        );
}
