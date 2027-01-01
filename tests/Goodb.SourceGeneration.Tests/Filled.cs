using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Runs the generator on a schema and its units, for the tests of what the schema fills.</summary>
internal static class Filled
{
    // CS8785, a warning, says that the generator threw and wrote nothing.
    public static string[] Diagnostics(string schema, string units = "") =>
        Errors(Run(schema, units));

    /// <summary>With the units in a file of their own, which is read although the schema is refused.</summary>
    public static string[] DiagnosticsOfTwoFiles(string schema, string units) =>
        Errors(
            Run(
                new TestAdditionalText("schema/app.goql", schema),
                new TestAdditionalText("schema/units.goql", $"module app\n{units}")
            )
        );

    public static string[] DiagnosticsOfSchemas(params (string Path, string Text)[] files) =>
        Errors(Run([.. files.Select(x => new TestAdditionalText(x.Path, x.Text))]));

    public static string GeneratedOfSchemas(params (string Path, string Text)[] files) =>
        string.Join(
            '\n',
            Run([.. files.Select(x => new TestAdditionalText(x.Path, x.Text))])
                .GeneratedTrees.Select(x => x.GetText().ToString())
        );

    public static string Generated(string schema, string units) =>
        string.Join('\n', Run(schema, units).GeneratedTrees.Select(x => x.GetText().ToString()));

    public static string[] GeneratedOf(params (string Path, string Text)[] files) =>
        [
            .. Run([.. files.Select(x => new TestAdditionalText(x.Path, x.Text))])
                .GeneratedTrees.Select(x => x.ToString()),
        ];

    public static IReadOnlyList<Diagnostic> CompileErrors(string schema, string units) =>
        GeneratedCodeCompilation.Errors(Source(schema, units), string.Empty);

    private static string[] Errors(GeneratorDriverRunResult result) =>
        [
            .. result
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error || x.Id == "CS8785")
                .Select(x =>
                    $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
                ),
        ];

    internal static GeneratorDriverRunResult Run(string schema, string units) =>
        Run(new TestAdditionalText("schema/app.goql", Source(schema, units)));

    private static GeneratorDriverRunResult Run(params TestAdditionalText[] files) =>
        GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(
                Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Filled"),
                System.Threading.CancellationToken.None
            )
            .GetRunResult();

    private static string Source(string schema, string units) => $"{schema}\n{units}";
}
