using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A literal given to a <c>DateTime</c> says which instant it is, or the build fails (ORM046).</summary>
public sealed class InstantLiteralTests
{
    [Test]
    [Arguments("\"2024-01-01T10:00:00\"")]
    [Arguments("\"2024-01-01\"")]
    [Arguments("\"2024-13-01T10:00:00Z\"")]
    [Arguments("\"tomorrow\"")]
    [Arguments("5")]
    public async Task Assigned_literal_that_is_not_an_instant_reports_ORM046(string literal)
    {
        var result = Run(
            $$"""
            entity Event { id: Int { constraint primary; } at: DateTime; }
            mutation m(@id: Int) { insert Event e { e.id = @id e.at = {{literal}} } }
            """
        );

        await AssertNotAnInstant(result);
    }

    [Test]
    [Arguments("at: DateTime { constraint min(\"2024-01-01\"); }")]
    [Arguments("at: DateTime { constraint range(\"2024-01-01T00:00:00Z\", \"2025-01-01\"); }")]
    [Arguments("at: DateTime { constraint one_of(\"2024-01-01T00:00:00\"); }")]
    [Arguments("at: DateTime; constraint check (at > \"2024-01-01 00:00:00\");")]
    [Arguments("at: DateTime; constraint check (\"2024-01-01\" <= (at));")]
    public async Task Constraint_literal_that_is_not_an_instant_reports_ORM046(string members)
    {
        var result = Run($"entity Event {{ id: Int {{ constraint primary; }} {members} }}");

        await AssertNotAnInstant(result);
    }

    [Test]
    public async Task Constraint_literal_is_rendered_in_UTC_for_each_dialect()
    {
        var result = Run(
            "entity Event { id: Int { constraint primary; } at: DateTime; name: String; "
                + "constraint check (at > \"2024-01-01T00:00:00-03:00\" && name != \"2024\"); }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Concat(result.GeneratedTrees.Select(x => x.ToString()));

        await Assert
            .That(generated)
            .Contains("TIMESTAMP WITH TIME ZONE '2024-01-01 03:00:00.000000+00'");

        await Assert.That(generated).Contains("\"at\" > '2024-01-01 03:00:00.000000' AND");
        await Assert.That(generated).Contains("\"name\" <> '2024'");
    }

    private static async Task AssertNotAnInstant(GeneratorDriverRunResult result)
    {
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM046"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("write ISO 8601 with its offset");
    }

    private static GeneratorDriverRunResult Run(string source) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", "module app;\n" + source))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
