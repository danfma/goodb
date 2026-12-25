using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>An abstract entity has no table, so nothing refers to it.</summary>
public sealed class AbstractReferenceTests
{
    private const string Party = """
        module app;

        abstract entity Party { id: Int { constraint primary; } }
        """;

    [Test]
    [Arguments("entity Deal { id: Int { constraint primary; } party: Party; }")]
    [Arguments("entity Deal { id: Int { constraint primary; } party: Party?; }")]
    [Arguments("entity Deal { id: Int { constraint primary; } parties: Set<Party>; }")]
    [Arguments("entity Deal { id: Int { constraint primary; } parties: List<Party>; }")]
    [Arguments("entity Person extending Party { boss: Party?; }")]
    public async Task Reference_to_an_abstract_entity_is_refused(string entity)
    {
        var result = Run($"{Party}\n{entity}");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM096"]);
        await Assert.That(result.Diagnostics[0].Location.GetLineSpan().Path).IsNotEmpty();
    }

    [Test]
    public async Task Reference_that_two_entities_inherit_is_reported_once()
    {
        var result = Run(
            $$"""
            {{Party}}

            abstract entity Owned { owner: Party; }
            entity Deal extending Party, Owned { }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM096"]);
    }

    [Test]
    public async Task Abstract_entity_that_nothing_extends_cannot_refer_to_one_either()
    {
        var result = Run($"{Party}\nabstract entity Owned {{ owner: Party; }}");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM096"]);
    }

    [Test]
    public async Task Units_that_use_the_refused_reference_do_not_break_the_generator()
    {
        var result = Run(
            $$"""
            {{Party}}

            entity Deal { id: Int { constraint primary; } party: Party; }

            query deals() { from d in Deal select d { id, party: { id } } }
            query of_party(@id: Int) { from d in Deal where d.party.id == @id select d }
            mutation add(@id: Int, @party: Int) { insert Deal d { d.id = @id d.party = @party } }
            """
        );

        await Assert.That(result.Results.Single().Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM096");
    }

    private static GeneratorDriverRunResult Run(string goql) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", goql))
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
