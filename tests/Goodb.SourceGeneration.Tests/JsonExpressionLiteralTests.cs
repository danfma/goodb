using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A text in an expression is a <c>Json</c> by the rule that says so for an assigned one.</summary>
public sealed class JsonExpressionLiteralTests
{
    private const string Schema = """
        module app;

        entity T {
          @primary id: Int;
          doc: Json?;
          raw: JsonText?;
        }
        """;

    [Test]
    [Arguments("query q() { from t in T where t.doc == \"{abc}\" select t }")]
    [Arguments("query q() { from t in T where \"{abc}\" != t.doc select t }")]
    [Arguments("query q() { from t in T where t.doc in [\"{abc}\"] select t }")]
    [Arguments("query q() { from t in T select { x = t.doc ?? \"{abc}\" } }")]
    [Arguments("mutation m() { update T t where t.id == 1 set { t.doc = t.doc ?? \"{abc}\" } }")]
    [Arguments("mutation m() { update T t where t.id == 1 set { t.raw = t.raw ?? \"{abc}\" } }")]
    public async Task A_text_that_is_no_document_is_refused(string unit)
    {
        var messages = Messages(unit);

        await Assert.That(messages.Length).IsEqualTo(1);
        await Assert.That(messages[0]).Contains("\"{abc}\" is not a value of type Json");
    }

    [Test]
    [Arguments("query q() { from t in T where t.doc == \"[1]\" select t }")]
    [Arguments("mutation m() { update T t where t.id == 1 set { t.doc = t.doc ?? \"{}\" } }")]
    public async Task A_document_is_taken(string unit)
    {
        await Assert.That(Messages(unit)).IsEmpty();
        await Assert.That(GeneratedCodeCompilation.Errors($"{Schema}\n{unit}", "")).IsEmpty();
    }

    // No document makes it a comparison that exists, so that is what is said.
    [Test]
    [Arguments("t.raw == \"{abc}\"")]
    [Arguments("\"{abc}\" == t.raw")]
    [Arguments("t.raw == \"1\"")]
    [Arguments("t.raw in [\"{abc}\"]")]
    public async Task A_comparison_of_JsonText_is_refused_as_such(string condition)
    {
        var diagnostics = Diagnostics($"query q() {{ from t in T where {condition} select t }}");

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM041"]);
    }

    private static string[] Messages(string unit) =>
        [.. Diagnostics(unit).Select(x => x.GetMessage(CultureInfo.InvariantCulture))];

    private static IReadOnlyList<Diagnostic> Diagnostics(string unit) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n{unit}"))
                .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
                .GetRunResult()
                .Diagnostics,
        ];
}
