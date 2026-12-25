using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Runs the generator on a schema and its units, for the tests of what the schema fills.</summary>
internal static class Filled
{
    // CS8785, a warning, says that the generator threw and wrote nothing.
    public static string[] Diagnostics(string schema, string units = "") =>
        [
            .. Run(schema, units)
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error || x.Id == "CS8785")
                .Select(x =>
                    $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
                ),
        ];

    public static string Generated(string schema, string units) =>
        string.Join('\n', Run(schema, units).GeneratedTrees.Select(x => x.GetText().ToString()));

    public static IReadOnlyList<Diagnostic> CompileErrors(string schema, string units) =>
        GeneratedCodeCompilation.Errors(Source(schema, units), string.Empty);

    private static GeneratorDriverRunResult Run(string schema, string units) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Source(schema, units)))
            .RunGenerators(
                Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Filled"),
                System.Threading.CancellationToken.None
            )
            .GetRunResult();

    private static string Source(string schema, string units) => $"{schema}\n{units}";
}
