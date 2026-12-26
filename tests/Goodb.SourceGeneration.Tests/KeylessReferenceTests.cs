using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A reference holds the key of its target, so a reference to an entity without one is a build error.</summary>
public sealed class KeylessReferenceTests
{
    private const string Target = "entity T { name: String; }";

    [Test]
    [Arguments("t: T;")]
    [Arguments("t: T?;")]
    public async Task A_reference_to_an_entity_without_a_key_is_a_build_error(string member)
    {
        var result = Run($"{Target}\nentity U {{ id: Int @primary; {member} }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM166"]);
    }

    [Test]
    public async Task The_error_is_at_the_reference_and_says_what_to_do()
    {
        var diagnostic = Run($"{Target}\nentity U {{ id: Int @primary; owner: T; }}")
            .Diagnostics.Single();

        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(message).Contains("'owner'");
        await Assert.That(message).Contains("'T'");
        await Assert.That(message).Contains("@primary");
        await Assert.That(diagnostic.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(2);
    }

    [Test]
    public async Task A_reference_that_is_inherited_is_reported_once()
    {
        var result = Run(
            $$"""
            {{Target}}
            abstract entity Owned { t: T; }
            entity U extending Owned { id: Int @primary; }
            entity V extending Owned { id: Int @primary; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM166"]);
    }

    // The collection is over the references of its elements, which point back to an entity without a key.
    [Test]
    public async Task A_collection_of_an_entity_without_a_key_reports_its_backlink()
    {
        var result = Run(
            """
            entity T { name: String; us: Set<U>; }
            entity U { id: Int @primary; t: T; }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM166"]);
    }

    [Test]
    public async Task An_entity_without_a_key_that_nothing_refers_to_is_accepted()
    {
        var result = Run($"{Target}\nentity U {{ name: String; }}");

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    private static GeneratorDriverRunResult Run(string declarations) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app;\n" + declarations))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
