using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>One column cannot hold a key of several members, so a reference to such an entity is a build error.</summary>
public sealed class CompositeKeyReferenceTests
{
    private const string Key = "@primary(a, b) entity K { a: Int; b: String; }";

    [Test]
    [Arguments("", "k: K;")]
    [Arguments("", "k: K?;")]
    [Arguments("@unique(k)", "k: K;")]
    [Arguments("@unique(n, k)", "k: K; n: Int;")]
    [Arguments("@check(k != other)", "k: K; other: K;")]
    public async Task A_reference_to_a_composite_key_is_a_build_error(
        string annotations,
        string members
    )
    {
        var result = Run($"{Key}\n{annotations} entity U {{ @primary id: Int; {members} }}");

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert
            .That(result.Diagnostics.Select(x => x.Id).Distinct())
            .IsEquivalentTo(["ORM165"]);
    }

    [Test]
    public async Task The_error_is_at_the_reference_and_says_what_to_declare_instead()
    {
        var source = $"{Key}\nentity U {{ @primary id: Int; owner: K?; }}";

        var diagnostic = Run(source).Diagnostics.Single();

        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).Contains("'K'");
        await Assert.That(message).Contains("'owner_a: Int?; owner_b: String?;'");
        await Assert.That(message).Contains("navigation");

        // Line 3 of the file, at the name of the target.
        await Assert.That(diagnostic.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(2);
    }

    // The key of a junction table is made of references, each held by a value of the type of the key it refers to.
    [Test]
    [Arguments("@primary(a, b) entity J { a: A; b: A; }", "'j_a: Int; j_b: Int;'")]
    [Arguments("@primary(a, n) entity J { a: A; n: String; }", "'j_a: Int; j_n: String;'")]
    public async Task The_advice_for_a_key_of_references_names_every_part(
        string junction,
        string advice
    )
    {
        var result = Run(
            $"entity A {{ @primary id: Int; }}\n{junction}\nentity U {{ @primary id: Int; j: J; }}"
        );

        var diagnostic = result.Diagnostics.Single();

        await Assert.That(diagnostic.Id).IsEqualTo("ORM165");

        await Assert.That(diagnostic.GetMessage(CultureInfo.InvariantCulture)).Contains(advice);
    }

    [Test]
    public async Task A_reference_that_is_inherited_is_reported_once()
    {
        var result = Run(
            $$"""
            {{Key}}
            abstract entity Owned { k: K; }
            entity U extending Owned { @primary id: Int; }
            entity V extending Owned { @primary id: Int; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM165"]);
    }

    [Test]
    public async Task A_key_that_is_inherited_is_composite_too()
    {
        var result = Run(
            """
            @primary(a, b)
            abstract entity Keyed { a: Int; b: Int; }
            entity K extending Keyed { c: Int; }
            entity U { @primary id: Int; k: K; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM165"]);
    }

    // The collection is over the references of its elements, so the one that points to a composite key is the error.
    [Test]
    public async Task A_collection_of_an_entity_with_a_composite_key_reports_its_backlink()
    {
        var result = Run(
            """
            @primary(a, b)
            entity K { a: Int; b: Int; us: Set<U>; }
            entity U { @primary id: Int; k: K; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM165"]);
    }

    [Test]
    [Arguments("query q() { from U u select u { id, k: { a } } }")]
    [Arguments("query q(n: Int) { from U u where u.k.a == n select u }")]
    [Arguments("query q() { from U u select { x = u.k.a } }")]
    [Arguments("query q() { from K k select k { a, us: { id } } }")]
    [Arguments("query q(n: Uuid) { from U u where u.k == n order by u.k select u }")]
    [Arguments("mutation m(n: Uuid) { insert U u { u.id = 1, u.k = n } returning u }")]
    [Arguments("mutation m(n: Uuid) { update U u where u.id == 1 set { u.k = n } }")]
    [Arguments(
        "mutation m() { with k = (insert K k { k.a = 1, k.b = \"x\" }) insert U u { u.id = 1, u.k = k } }"
    )]
    public async Task A_unit_over_such_a_reference_does_not_take_the_generator_down(string unit)
    {
        var result = Run(
            $$"""
            @primary(a, b)
            entity K { a: Int; b: String; us: Set<U>; }
            entity U { @primary id: Int; k: K; }
            {{unit}}
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM165");
    }

    // What the advice leads to: the members of the key as values, and elements that have a composite key themselves.
    [Test]
    [Arguments("@unique(k_a, k_b) entity U { @primary id: Int; k_a: Int; k_b: String; }")]
    [Arguments(
        "@primary(a, b) entity U { a: Int; b: Int; owner: K2; } entity K2 { @primary id: Int; us: Set<U>; }"
    )]
    public async Task What_needs_no_column_for_a_composite_key_is_accepted(string entities)
    {
        var result = Run($"{Key}\n{entities}");

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    private static GeneratorDriverRunResult Run(string declarations) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app;\n" + declarations))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
