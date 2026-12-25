using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>An abstract entity has no table, so no unit means it by a name it reads or writes.</summary>
public sealed class AbstractEntityResolutionTests
{
    private const string Concrete = """
        module crm;

        entity Party { id: Int { constraint primary; } name: String; }
        """;

    private const string Abstract = """
        abstract entity Party { code: Int; }
        """;

    [Test]
    [Arguments("query q() { from p in Party select p }")]
    [Arguments(
        "mutation q(@id: Int, @name: String) { insert Party p { p.id = @id p.name = @name } }"
    )]
    public async Task Unit_of_the_module_of_the_abstract_entity_means_the_concrete_one(string unit)
    {
        var result = Run($"module app;\n{Abstract}\n{unit}", Concrete);

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(string.Join("\n", result.GeneratedTrees.Select(x => x.ToString())))
            .Contains("\"crm\".\"party\"");
    }

    [Test]
    public async Task Abstract_entity_of_another_module_does_not_make_a_name_ambiguous()
    {
        var result = Run(
            "module app;\nquery q() { from p in Party select p }",
            Concrete,
            $"module sales;\n{Abstract}"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Name_of_an_abstract_entity_alone_is_an_undefined_entity()
    {
        var result = Run($"module app;\n{Abstract}\nquery q() {{ from p in Party select p }}");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM010"]);
    }

    [Test]
    public async Task Reference_to_an_abstract_entity_still_takes_a_key()
    {
        var result = Run(
            """
            module app;
            abstract entity Party { id: Int { constraint primary; } }
            entity Deal { id: Int { constraint primary; } party: Party; }
            mutation q(@id: Int) { insert Deal d { d.id = @id d.party = @id } }
            """,
            Concrete
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(result.GeneratedTrees.Any(x => x.ToString().Contains("AppCommands")))
            .IsTrue();
    }

    private static GeneratorDriverRunResult Run(params string[] files) =>
        GeneratorTestHarness
            .CreateDriver([
                .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
            ])
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
