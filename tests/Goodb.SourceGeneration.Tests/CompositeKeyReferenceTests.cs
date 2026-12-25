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
    private const string Key = "entity K { a: Int; b: String; constraint primary on (a, b); }";

    [Test]
    [Arguments("k: K;")]
    [Arguments("k: K?;")]
    [Arguments("k: K; constraint unique on (k);")]
    [Arguments("k: K; n: Int; constraint unique on (n, k);")]
    [Arguments("k: K; other: K; constraint check (k != other);")]
    public async Task A_reference_to_a_composite_key_is_a_build_error(string members)
    {
        var result = Run($"{Key}\nentity U {{ id: Int {{ constraint primary; }} {members} }}");

        await Assert.That(result.Results[0].Exception).IsNull();

        await Assert
            .That(result.Diagnostics.Select(x => x.Id).Distinct())
            .IsEquivalentTo(["ORM165"]);
    }

    [Test]
    public async Task The_error_is_at_the_reference_and_says_what_to_declare_instead()
    {
        var source = $"{Key}\nentity U {{ id: Int {{ constraint primary; }} owner: K?; }}";

        var diagnostic = Run(source).Diagnostics.Single();

        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).Contains("'K'");
        await Assert.That(message).Contains("'owner_a: Int?; owner_b: String?;'");
        await Assert.That(message).Contains("navigation");

        // Line 3 of the file, at the name of the target.
        await Assert.That(diagnostic.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(2);
    }

    [Test]
    public async Task A_reference_that_is_inherited_is_reported_once()
    {
        var result = Run(
            $$"""
            {{Key}}
            abstract entity Owned { k: K; }
            entity U extending Owned { id: Int { constraint primary; } }
            entity V extending Owned { id: Int { constraint primary; } }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM165"]);
    }

    [Test]
    public async Task A_key_that_is_inherited_is_composite_too()
    {
        var result = Run(
            """
            abstract entity Keyed { a: Int; b: Int; constraint primary on (a, b); }
            entity K extending Keyed { c: Int; }
            entity U { id: Int { constraint primary; } k: K; }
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
            entity K { a: Int; b: Int; us: Set<U>; constraint primary on (a, b); }
            entity U { id: Int { constraint primary; } k: K; }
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
            entity K { a: Int; b: String; us: Set<U>; constraint primary on (a, b); }
            entity U { id: Int { constraint primary; } k: K; }
            {{unit}}
            """
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM165");
    }

    // What the advice leads to: the members of the key as values, and elements that have a composite key themselves.
    [Test]
    [Arguments(
        "entity U { id: Int { constraint primary; } k_a: Int; k_b: String; constraint unique on (k_a, k_b); }"
    )]
    [Arguments(
        "entity U { a: Int; b: Int; owner: K2; constraint primary on (a, b); } entity K2 { id: Int { constraint primary; } us: Set<U>; }"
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
