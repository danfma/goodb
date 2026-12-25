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
    private const string Id = "@primary id: Int;";

    [Test]
    public async Task A_reference_takes_the_column_annotation()
    {
        var result = Run(
            $$"""
            entity A { {{Id}} }
            entity B { {{Id}} @column("owner") a: A; }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("@column(\"x\") as: Set<B>;")]
    [Arguments("@unique as: List<B>;")]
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
    [Arguments("@unique a: A;", "ORM036")]
    [Arguments("@other(\"x\") a: A;", "ORM106")]
    [Arguments("@column(1) a: A;", "ORM109")]
    public async Task A_reference_takes_nothing_else(string reference, string id)
    {
        var result = Run(
            $$"""
            entity A { {{Id}} }
            entity B { {{Id}} {{reference}} }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    [Test]
    [Arguments("@column(\"a_id\") key: Int; a: A;", "a_id")]
    [Arguments("x: Int; @column(\"x\") a: A;", "x")]
    [Arguments("@column(\"x\") a: A; @column(\"x\") c: A;", "x")]
    [Arguments("@column(\"X\") a: A; x: Int;", "x")]
    [Arguments("x: Int; @column(\"X\") y: Int;", "X")]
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
    [Arguments("@unique(a, n)")]
    [Arguments("@check(a != n)")]
    [Arguments("@check(a > 0)")]
    public async Task A_constraint_of_the_entity_may_name_a_reference(string constraint)
    {
        var result = Run(
            $$"""
            entity A { {{Id}} }
            {{constraint}}
            entity B { {{Id}} @column("owner") a: A; n: Int; }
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
    [Arguments("@primary(a)", "ORM036")]
    [Arguments("@unique(others)", "ORM031")]
    public async Task A_constraint_may_not_name_these(string constraint, string id)
    {
        var result = Run(
            $$"""
            entity A { {{Id}} }
            entity C { {{Id}} b: B; }
            {{constraint}}
            entity B { n: Int; a: A; others: Set<C>; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains(id);
    }

    private static GeneratorDriverRunResult Run(string entities) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("app.goql", "module app;\n" + entities))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
