using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Projects;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Goodb.Parity.Tests;

/// <summary>What one of the two says of a project: a line for each diagnostic.</summary>
internal static class Reports
{
    public static IReadOnlyList<string> OfTheGenerator(
        IReadOnlyList<(string Path, string Text)> files,
        GeneratorConfig settings
    )
    {
        var result = CSharpGeneratorDriver
            .Create(
                generators: [new SourceGeneration.GoodbGenerator().AsSourceGenerator()],
                additionalTexts: [.. files.Select(x => new Given(x.Path, x.Text))],
                optionsProvider: new Settings(settings)
            )
            .RunGenerators(CSharpCompilation.Create("Parity"))
            .GetRunResult()
            .Results[0];

        if (result.Exception is { } failure)
        {
            throw new InvalidOperationException("The generator failed.", failure);
        }

        return Sorted(
            result.Diagnostics.Select(x =>
            {
                var place = x.Location.GetLineSpan();

                return Line(
                    x.Id,
                    x.Severity.ToString(),
                    x.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
                    place.Path,
                    $"{x.Location.SourceSpan.Start}+{x.Location.SourceSpan.Length}",
                    $"{place.StartLinePosition.Line},{place.StartLinePosition.Character}-{place.EndLinePosition.Line},{place.EndLinePosition.Character}"
                );
            })
        );
    }

    public static IReadOnlyList<string> OfTheLibrary(
        IReadOnlyList<(string Path, string Text)> files,
        GeneratorConfig settings
    ) =>
        Sorted(
            ProjectCheck
                .Run([.. files.Select(x => new ProjectFile(x.Path, x.Text))], settings)
                .Diagnostics.Select(x =>
                {
                    var place = x.Location!;

                    return Line(
                        x.Descriptor.Id,
                        x.Descriptor.DefaultSeverity.ToString(),
                        string.Format(
                            System.Globalization.CultureInfo.InvariantCulture,
                            x.Descriptor.MessageFormat,
                            [.. x.MessageArgs]
                        ),
                        place.FilePath,
                        $"{place.TextSpan.Start}+{place.TextSpan.Length}",
                        $"{place.LineSpan.Start.Line},{place.LineSpan.Start.Character}-{place.LineSpan.End.Line},{place.LineSpan.End.Character}"
                    );
                })
        );

    /// <summary>
    /// The files that have something the parser refuses. The generator writes no code for one, and so says nothing of
    /// its units, which the library judges all the same.
    /// </summary>
    public static IReadOnlyList<string> BrokenFiles(
        IReadOnlyList<(string Path, string Text)> files,
        GeneratorConfig settings
    ) =>
        [
            .. ProjectCheck
                .Run([.. files.Select(x => new ProjectFile(x.Path, x.Text))], settings)
                .Files.Where(x => x.Units.Diagnostics.Count > 0)
                .Select(x => x.Path),
        ];

    public static bool IsAbout(string line, IReadOnlyList<string> files) =>
        files.Contains(line.Split(" | ")[3], StringComparer.Ordinal);

    private static string Line(params string[] parts) => string.Join(" | ", parts);

    private static List<string> Sorted(IEnumerable<string> lines) =>
        [.. lines.Order(StringComparer.Ordinal)];

    private sealed class Given(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(text);
    }

    // The settings of a project as the build gives them to the generator.
    private sealed class Settings(GeneratorConfig settings) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } =
            new Values(
                new Dictionary<string, string?>
                {
                    ["build_property.RootNamespace"] = settings.RootNamespace,
                    ["build_property.ProjectDir"] = settings.ProjectDir,
                    ["build_property.GoodbNamingConvention"] = NamingConventions.Written(
                        settings.Naming
                    ),
                }
            );

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Values.Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Values.Empty;
    }

    private sealed class Values(Dictionary<string, string?> values) : AnalyzerConfigOptions
    {
        public static readonly Values Empty = new([]);

        public override bool TryGetValue(
            string key,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value
        ) => (values.TryGetValue(key, out value) && value is not null);
    }
}
