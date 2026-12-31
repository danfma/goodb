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

    /// <summary>
    /// The one generated file whose name has <paramref name="part"/>, followed by the files with its SQL for each of
    /// several databases (095).
    /// </summary>
    public static string WithSql(this GeneratorDriverRunResult result, string part)
    {
        var sources = result.Results.Single().GeneratedSources;

        var file = sources.Single(x =>
            !HasSqlAlone(x.HintName) && x.HintName.Contains(part, StringComparison.Ordinal)
        );

        var stem = file.HintName[..^"g.cs".Length];

        return string.Concat(
            sources
                .Where(x =>
                    HasSqlAlone(x.HintName) && x.HintName.StartsWith(stem, StringComparison.Ordinal)
                )
                .Prepend(file)
                .Select(x => x.SourceText.ToString())
        );
    }

    private static bool HasSqlAlone(string name) =>
        name.EndsWith(".Sql.g.cs", StringComparison.Ordinal)
        || name.EndsWith(".PostgreSql.g.cs", StringComparison.Ordinal)
        || name.EndsWith(".Sqlite.g.cs", StringComparison.Ordinal);

    private static string WithoutCarriedFiles(string source)
    {
        var start = source.IndexOf("            Sources = new", StringComparison.Ordinal);

        return start < 0 ? source : source[..start];
    }
}
