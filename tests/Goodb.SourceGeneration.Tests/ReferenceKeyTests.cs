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
    [Arguments("code: Int? { constraint primary; }")]
    [Arguments("code: Int?; constraint primary on (code);")]
    [Arguments("code: String?; constraint primary on (code);")]
    public async Task An_entity_with_an_optional_key_member_still_compiles(string members)
    {
        var errors = GeneratedCodeCompilation.Errors($$"""entity Target { {{members}} }""", "");

        await Assert.That(errors).IsEmpty();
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

    // The schema reports ORM002; a unit that writes the reference is left out without a crash that would hide it.
    [Test]
    [Arguments("insert Owner o { o.id = id o.target = key }")]
    [Arguments("insert Owner o { o.id = id o.target = \"x\" }")]
    [Arguments("with t = (insert Owner x { x.id = id }) insert Owner o { o.id = id o.target = t }")]
    public async Task Assignment_to_a_reference_to_a_missing_entity_keeps_ORM002(string body)
    {
        var result = Run(
            $$"""
            entity Owner { id: Int { constraint primary; } target: Trget?; }
            mutation link(id: Int, key: Uuid) { {{body}} }
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM002"]);
    }

    [Test]
    [Arguments("query q() { from o in Owner select o { target: { id } } }")]
    [Arguments("query q(key: Uuid) { from o in Owner where o.target.id == key select o }")]
    public async Task Query_through_a_reference_to_a_missing_entity_keeps_ORM002(string unit)
    {
        var result = Run(
            $"entity Owner {{ id: Int {{ constraint primary; }} target: Trget?; }} {unit}"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM002");
    }

    private static GeneratorDriverRunResult Run(string source) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app;\n" + source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
