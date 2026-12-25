using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Only <c>unique</c> and <c>primary</c> of an entity name members with <c>on (…)</c>.</summary>
public sealed class ConstraintTargetTests
{
    [Test]
    [Arguments("b: Int { constraint unique on (a, b); }")]
    [Arguments("b: Int { constraint unique on (b); }")]
    [Arguments("b: Int { constraint primary on (a, b); }")]
    [Arguments("b: Int { constraint check (b > a) on (a); }")]
    [Arguments("b: Int { constraint min(1) on (a); }")]
    [Arguments("b: Int; constraint check (b > a) on (a);")]
    public async Task Targets_that_would_be_ignored_are_refused(string members)
    {
        var diagnostics = Diagnostics(members);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM036"]);
        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("on (…)");
    }

    [Test]
    public async Task A_constraint_of_a_scalar_takes_no_targets()
    {
        var diagnostics = Diagnostics(
            "b: Code;",
            "scalar Code extending Int { constraint unique on (a, b); }\n"
        );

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
                    $"module app;\n{declarations}entity E {{ a: Int {{ constraint primary; }} {members} }}"
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
