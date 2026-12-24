using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A write whose filter cannot be honored is refused, never run with another filter or with none.</summary>
public sealed class WriteFilterTests
{
    [Test]
    [Arguments("mutation m(@name: String) { delete Article a where a.writer.name == @name }")]
    [Arguments(
        "mutation m(@id: Uuid, @name: String) { update Article a where a.writer.id == @id set { a.name = @name } }"
    )]
    [Arguments("mutation m(@city: String) { delete Article a where a.writer.city == @city }")]
    [Arguments(
        "mutation m(@id: Uuid, @name: String) { with w = (update Article a where a.writer.id == @id set { a.name = @name } returning a) delete Author x where x.id == @id }"
    )]
    public async Task Write_filtered_through_a_reference_reports_ORM042(string mutation)
    {
        var result = Run(mutation);

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM042"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .StartsWith("Mutation 'm' filters by 'writer.");

        await Assert
            .That(result.GeneratedTrees.Any(x => x.ToString().Contains("AppCommands")))
            .IsFalse();
    }

    [Test]
    public async Task Write_filtered_by_its_own_members_is_accepted()
    {
        var result = Run("mutation m(@name: String) { delete Article a where a.name == @name }");

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(string.Concat(result.GeneratedTrees.Select(x => x.ToString())))
            .Contains("DELETE FROM \"app\".\"article\" WHERE \"name\" = $1");
    }

    [Test]
    [Arguments("mutation m(@name: String) { delete Article a where b.name == @name }")]
    [Arguments("mutation m(@name: String) { delete Article a where a.name == }")]
    [Arguments("mutation m(@name: String) { delete Article a where }")]
    public async Task Write_with_a_filter_that_does_not_parse_emits_no_command(string mutation)
    {
        var result = Run(mutation);

        await Assert.That(result.Diagnostics).IsNotEmpty();

        await Assert
            .That(string.Concat(result.GeneratedTrees.Select(x => x.ToString())))
            .DoesNotContain("DELETE FROM");
    }

    private static Microsoft.CodeAnalysis.GeneratorDriverRunResult Run(string mutation)
    {
        var source = $$"""
            module app;

            entity Author { id: Uuid { constraint primary; } name: String; city: String; }
            entity Article { id: Uuid { constraint primary; } name: String; writer: Author; }

            {{mutation}}
            """;

        return GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
    }
}
