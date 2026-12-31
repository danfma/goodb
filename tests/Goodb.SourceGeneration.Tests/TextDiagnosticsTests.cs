using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What the text functions, the choices and the keys refuse (025 FR-008 to FR-020).</summary>
public sealed class TextDiagnosticsTests
{
    [Test]
    [Arguments("a.title like words", "ORM065 'words':", "'contains(…)' or 'starts_with(…)'")]
    [Arguments("a.title like a.title", "ORM065 'a.title':", "literal pattern")]
    [Arguments("a.title like \"a\\\\b\"", "ORM065 ", "followed by")]
    [Arguments("a.title like \"a\\n\"", "ORM065 ", "control character")]
    [Arguments("a.words like \"a%\"", "ORM065 'like':", "not a Int")]
    [Arguments("contains(a.title, 1)", "ORM065 '1':", "not a value of type String")]
    [Arguments("a.title.Contains()", "ORM065 'Contains':", "one argument")]
    [Arguments("contains(a.title)", "ORM065 ", "two arguments")]
    [Arguments("trim(a.title, \"x\") == words", "ORM065 ", "one argument")]
    [Arguments("a.title.Replace(\"x\") == words", "ORM065 'Replace':", "not a method")]
    [Arguments("a.words.Contains(\"x\")", "ORM065 'Contains':", "takes a String, not a Int")]
    [Arguments(
        "a.words.Length == 1",
        "ORM065 'Length':",
        "was of a String or a Bytes, not of a Int"
    )]
    [Arguments("trim(a.title).Size == 1", "ORM065 'Size':", "not a property")]
    [Arguments("a.title + 1 == words", "ORM065 '+':", "two numbers")]
    [Arguments("a.title - a.title == words", "ORM065 '-':", "two numbers")]
    [Arguments("a.words ?? 1", "ORM065 '??':", "can be null")]
    [Arguments("(a.done ? a.words : a.title) == 1", "ORM065 '?':", "one type")]
    [Arguments("(a.done ? a.price : a.rating) == 1", "ORM065 '?':", "one type")]
    public async Task A_refused_form_is_located(string predicate, string at, string message)
    {
        var diagnostics = Diagnose(predicate);

        await Assert.That(diagnostics[0]).StartsWith(at);
        await Assert.That(diagnostics[0]).Contains(message);
    }

    [Test]
    [Arguments("!contains(a.title, words) && starts_with(a.title, \"a\")")]
    [Arguments("length(a.editor.nick) > 0 && length(trim(a.writer.name)) == 1")]
    [Arguments("(a.editor.nick ?? a.title) like \"a%\"")]
    [Arguments("(a.done ? a.words : 0) > (a.rating ?? 1)")]
    [Arguments("a.done ? a.words > 1 : a.editor.nick is null")]
    [Arguments("a.title + a.writer.name == words + \"!\"")]
    public async Task An_accepted_form_has_no_diagnostic(string predicate)
    {
        await Assert.That(Diagnose(predicate)).IsEmpty();
    }

    [Test]
    [Arguments("lower")]
    [Arguments("upper")]
    public async Task Changing_case_warns_about_sqlite(string function)
    {
        var diagnostics = Diagnose($"{function}(a.title) == words");

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"ORM066 '{function}(a.title)':");
        await Assert.That(diagnostics[0]).Contains("ASCII");

        var generated = UnitRun.Generated(
            $"query q(words: String) {{ from a in Article where {function}(a.title) == words select a }}"
        );

        await Assert.That(generated).Contains("Q(string words");
    }

    [Test]
    [Arguments("order by 1", "takes a value of the row")]
    [Arguments("order by words", "takes a value of the row")]
    [Arguments("order by a.tags", "collection")]
    public async Task A_key_that_cannot_sort_is_refused(string clause, string message)
    {
        var diagnostics = UnitRun.Diagnostics(
            $"query q(words: String, extra: String? = null) {{ from a in Article {clause} select a }}"
        );

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).Contains(message);
    }

    [Test]
    public async Task A_key_made_of_a_parameter_that_may_be_left_out_sorts_as_a_missing_one()
    {
        const string unit =
            "query q(extra: String?) { from a in Article order by a.title + extra select a }";

        var asked = UnitRun.Generated(unit);
        var left = UnitRun.Generated(unit.Replace("String?", "String? = null"));

        await Assert.That(left).Contains("ORDER BY");
        await Assert
            .That(left.Replace("extra = default", "extra").Replace("? = null", "?"))
            .IsEqualTo(asked);
    }

    [Test]
    public async Task A_selected_value_made_of_a_parameter_that_may_be_left_out_may_be_missing()
    {
        const string unit =
            "query q(extra: Int? = null) { from a in Article select { n = a.words + extra } }";

        await Assert.That(UnitRun.Diagnostics(unit)).IsEmpty();
        await Assert.That(UnitRun.Generated(unit)).Contains("int? N");
    }

    [Test]
    [Arguments("name.Contains(\"a\")")]
    [Arguments("name like \"a%\"")]
    [Arguments("name.Length > 0")]
    [Arguments("size > 0 ? name == \"a\" : size == 0")]
    public async Task A_check_takes_nothing_of_this(string check)
    {
        var diagnostics = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/check.goql",
                    $"module checks; entity Thing {{ id: Int @primary; name: String; size: Int; rules {{ check({check}) }} }}"
                )
            )
            .RunGenerators(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;

        await Assert.That(diagnostics).IsNotEmpty();
    }

    private static string[] Diagnose(string predicate) =>
        UnitRun.Diagnostics(
            $"query q(words: String) {{ from a in Article where {predicate} select a }}"
        );
}
