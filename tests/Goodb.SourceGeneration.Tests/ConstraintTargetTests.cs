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
    [Arguments("b: Int @unique(a, b);", "ORM036", "names members")]
    [Arguments("b: Int @unique(b);", "ORM036", "names members")]
    [Arguments("b: Int @primary(a, b);", "ORM036", "names members")]
    [Arguments("b: Int @check(b > a, a);", "ORM001", "@check(")]
    [Arguments("b: Int @min(1, a);", "ORM118", "one bound")]
    [Arguments("b: Int; c: Int @check(b > a, a);", "ORM001", "@check(")]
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
        var diagnostics = Diagnostics("b: Code;", "scalar Code extending Int @unique(a, b);\n");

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
                    $"module app;\n{declarations}entity E {{ a: Int @primary; {members} }}"
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Diagnostics;
}
