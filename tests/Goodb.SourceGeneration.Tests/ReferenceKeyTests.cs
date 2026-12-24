using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A value assigned to a reference is checked against the key of its target, if the target has one.</summary>
public sealed class ReferenceKeyTests
{
    [Test]
    [Arguments("name: String;")]
    [Arguments("a: Int; b: Int; constraint primary on (a, b);")]
    public async Task Reference_to_an_entity_without_a_single_key_still_emits_its_mutation(
        string members
    )
    {
        var result = Run(
            $$"""
            entity Target { {{members}} }
            entity Owner { id: Int { constraint primary; } target: Target; }
            mutation link(id: Int, target: Uuid) { insert Owner o { o.id = id o.target = target } }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(string.Concat(result.GeneratedTrees.Select(x => x.ToString())))
            .Contains("INSERT INTO \"app\".\"owner\"");
    }

    [Test]
    [Arguments("DateTime", "\"yesterday\"", "ORM046")]
    [Arguments("Decimal", "\"ten\"", "ORM047")]
    public async Task Literal_assigned_to_a_reference_is_checked_as_the_key_of_the_target(
        string keyType,
        string literal,
        string id
    )
    {
        var result = Run(
            $$"""
            entity Target { id: {{keyType}} { constraint primary; } }
            entity Owner { id: Int { constraint primary; } target: Target; }
            mutation link(id: Int) { insert Owner o { o.id = id o.target = {{literal}} } }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    [Test]
    [Arguments("price: Decimal { constraint max(999999999999999999999999999999); }")]
    [Arguments("price: Decimal { constraint one_of(\"ten\"); }")]
    [Arguments("price: Decimal; constraint check (price < 999999999999999999999999999999);")]
    [Arguments("price: Decimal; constraint check (price > -999999999999999999999999999999);")]
    public async Task Constraint_literal_that_is_not_a_decimal_reports_ORM047(string members)
    {
        var result = Run($"entity Item {{ id: Int {{ constraint primary; }} {members} }}");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM047"]);
    }

    private static GeneratorDriverRunResult Run(string source) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app;\n" + source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
