using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 027: what may name a column.</summary>
public sealed class ReferenceColumnDiagnosticsTests
{
    private const string Id = "id: Int { constraint primary; }";

    [Test]
    public async Task A_reference_takes_the_column_annotation()
    {
        var result = Run(
            $$"""
            entity A { {{Id}} }
            entity B { {{Id}} a: A { annotation column("owner"); } }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("as: Set<B> { annotation column(\"x\"); }")]
    [Arguments("as: List<B> { constraint unique; }")]
    public async Task A_collection_takes_no_annotation(string collection)
    {
        var result = Run(
            $$"""
            entity A { {{Id}} {{collection}} }
            entity B { {{Id}} a: A; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM036"]);
    }

    [Test]
    [Arguments("a: A { constraint unique; }")]
    [Arguments("a: A { annotation other(\"x\"); }")]
    [Arguments("a: A { annotation column(1); }")]
    public async Task A_reference_takes_nothing_else(string reference)
    {
        var result = Run(
            $$"""
            entity A { {{Id}} }
            entity B { {{Id}} {{reference}} }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM036"]);
    }

    [Test]
    [Arguments("key: Int { annotation column(\"a_id\"); } a: A;", "a_id")]
    [Arguments("x: Int; a: A { annotation column(\"x\"); }", "x")]
    [Arguments("a: A { annotation column(\"x\"); } c: A { annotation column(\"x\"); }", "x")]
    [Arguments("a: A { annotation column(\"X\"); } x: Int;", "x")]
    [Arguments("x: Int; y: Int { annotation column(\"X\"); }", "X")]
    public async Task Two_members_of_one_column_are_reported(string members, string column)
    {
        var result = Run(
            $$"""
            entity A { {{Id}} }
            entity B { {{Id}} {{members}} }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains($"'{column}'");
    }

    [Test]
    [Arguments("constraint unique on (a, n);")]
    [Arguments("constraint check (a != n);")]
    [Arguments("constraint check (a > 0);")]
    public async Task A_constraint_of_the_entity_may_name_a_reference(string constraint)
    {
        var result = Run(
            $$"""
            entity A { {{Id}} }
            entity B { {{Id}} a: A { annotation column("owner"); } n: Int; {{constraint}} }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var binding = result
            .Results[0]
            .GeneratedSources.Single(x => x.HintName.Contains("B.Binding"))
            .SourceText.ToString();

        await Assert.That(binding).Contains("\"owner\"");
    }

    // A composite key over references is another feature; a collection has no column.
    [Test]
    [Arguments("constraint primary on (a, n);")]
    [Arguments("constraint unique on (others);")]
    public async Task A_constraint_may_not_name_these(string constraint)
    {
        var result = Run(
            $$"""
            entity A { {{Id}} }
            entity C { {{Id}} b: B; }
            entity B { n: Int; a: A; others: Set<C>; {{constraint}} }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM031");
    }

    private static GeneratorDriverRunResult Run(string entities) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("app.goql", "module app;\n" + entities))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
