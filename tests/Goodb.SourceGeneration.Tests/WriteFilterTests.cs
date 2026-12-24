using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A write whose filter cannot be honored is refused, never run with another filter or with none.</summary>
public sealed class WriteFilterTests
{
    [Test]
    [Arguments("delete Article a where a.writer.name == @name", "\"writer\".\"name\" = $1")]
    [Arguments(
        "update Article a where a.writer.id == @id set { a.name = @name }",
        "\"writer\".\"id\" = $2"
    )]
    [Arguments("delete Article a where a.writer.city == @name", "\"writer\".\"city\" = $1")]
    public async Task A_filter_through_a_reference_reads_the_referenced_row(
        string write,
        string condition
    )
    {
        var result = Run($"mutation m(@id: Uuid, @name: String) {{ {write} }}");
        var generated = string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(result.Diagnostics).IsEmpty();

        await Assert
            .That(generated)
            .Contains(
                "WHERE EXISTS (SELECT 1 FROM (SELECT 1) AS \"__one\" INNER JOIN \"app\".\"author\" \"writer\""
            );

        await Assert.That(generated).Contains($"WHERE {condition})");
        await Assert.That(generated).Contains("\"app\".\"article\" AS \"a\"");
    }

    [Test]
    [Arguments("delete Article a where a.name == @name && a.writer.nam == @name")]
    [Arguments("delete Article a where a.writr.name == @name")]
    [Arguments("delete Article a where a.name == @name where a.writer.name == @id")]
    public async Task A_filter_that_cannot_be_typed_writes_no_command(string write)
    {
        var result = Run($"mutation m(@id: Uuid, @name: String) {{ {write} }}");

        await Assert.That(result.Diagnostics).IsNotEmpty();

        await Assert
            .That(string.Concat(result.GeneratedTrees.Select(x => x.ToString())))
            .DoesNotContain("DELETE FROM");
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
