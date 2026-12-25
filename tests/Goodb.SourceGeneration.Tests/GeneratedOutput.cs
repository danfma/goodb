using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What the generator makes of some files, to assert on.</summary>
internal static class GeneratedOutput
{
    public static GeneratorDriverRunResult Run(params (string Path, string Text)[] files) =>
        GeneratorTestHarness
            .CreateDriver([
                .. files.Select(x => new TestAdditionalText(x.Path, x.Text) as AdditionalText),
            ])
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();

    public static GeneratorDriverRunResult Run(string goql) => Run(("schema/app.goql", goql));

    public static IReadOnlyList<string> Ids(GeneratorDriverRunResult result) =>
        [.. result.Diagnostics.Select(x => x.Id)];

    public static IReadOnlyList<string> Messages(GeneratorDriverRunResult result) =>
        [.. result.Diagnostics.Select(x => x.GetMessage(null))];

    /// <summary>
    /// Every generated source by its name. The text of the schema files that the snapshot carries (031) is as written, so
    /// it is left out: nothing else may differ between two spellings of one schema.
    /// </summary>
    public static string Sources(GeneratorDriverRunResult result) =>
        string.Join(
            "\n----\n",
            result
                .Results.Single()
                .GeneratedSources.OrderBy(x => x.HintName, StringComparer.Ordinal)
                .Select(x => $"{x.HintName}\n{WithoutCarriedFiles(x.SourceText.ToString())}")
        );

    private static string WithoutCarriedFiles(string source)
    {
        var start = source.IndexOf("            Sources = new", StringComparison.Ordinal);

        return start < 0 ? source : source[..start];
    }
}
