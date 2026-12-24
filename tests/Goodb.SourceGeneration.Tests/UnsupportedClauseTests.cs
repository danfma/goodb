using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What the grammar reads but a unit cannot do is a build error, never ignored.</summary>
public sealed class UnsupportedClauseTests
{
    private const string Schema = """
        module app;

        entity P { id: Int { constraint primary; } first: String; author: Q?; }
        entity Q { id: Int { constraint primary; } name: String; }
        """;

    [Test]
    [Arguments("select p into Does.Not.Exist")]
    [Arguments("select { p.first } into Person")]
    [Arguments("select p { first } into Person")]
    public async Task Into_outside_a_composition_is_refused(string select)
    {
        var diagnostics = Diagnostics($"query q() {{ from P p {select} }}");

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM059"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'into'");
    }

    private static IReadOnlyList<Diagnostic> Diagnostics(string unit) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n{unit}"))
                .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
                .GetRunResult()
                .Diagnostics,
        ];
}
