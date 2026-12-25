using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Only <c>@unique</c> and <c>@primary</c> of an entity name members.</summary>
public sealed class ConstraintTargetTests
{
    [Test]
    [Arguments("@unique(a, b) b: Int;", "ORM036", "names members")]
    [Arguments("@unique(b) b: Int;", "ORM036", "names members")]
    [Arguments("@primary(a, b) b: Int;", "ORM036", "names members")]
    [Arguments("@check(b > a, a) b: Int;", "ORM001", "@check(")]
    [Arguments("@min(1, a) b: Int;", "ORM118", "one bound")]
    [Arguments("b: Int; @check(b > a, a) c: Int;", "ORM001", "@check(")]
    public async Task Targets_that_would_be_ignored_are_refused(
        string members,
        string id,
        string message
    )
    {
        var diagnostics = Diagnostics(members);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(message);
    }

    [Test]
    public async Task A_constraint_of_a_scalar_takes_no_targets()
    {
        var diagnostics = Diagnostics("b: Code;", "@unique(a, b) scalar Code extending Int;\n");

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM036"]);
    }

    private static System.Collections.Immutable.ImmutableArray<Diagnostic> Diagnostics(
        string members,
        string declarations = ""
    ) =>
        GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    $"module app;\n{declarations}entity E {{ @primary a: Int; {members} }}"
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
