using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Groups;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Views;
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
        ProjectSettings settings
    )
    {
        var result = CSharpGeneratorDriver
            .Create(
                generators: [new SourceGeneration.GoodbGenerator().AsSourceGenerator()],
                additionalTexts: [.. files.Select(x => new Given(x.Path, x.Text))],
                optionsProvider: OptionsOf(settings)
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

    /// <summary>The settings of a project as the build gives them to the generator.</summary>
    public static AnalyzerConfigOptionsProvider OptionsOf(ProjectSettings settings) =>
        new Settings(settings);

    public static IReadOnlyList<string> OfTheLibrary(
        IReadOnlyList<(string Path, string Text)> files,
        ProjectSettings settings
    ) =>
        Sorted(
            ProjectCheck
                .Run([.. files.Select(x => new ProjectFile(x.Path, x.Text))], settings)
                .Diagnostics.Select(Line)
        );

    /// <summary>
    /// The files that have something the parser refuses. The generator writes no code for one, and so says nothing of
    /// its units, which the library judges all the same.
    /// </summary>
    public static IReadOnlyList<string> BrokenFiles(
        IReadOnlyList<(string Path, string Text)> files,
        ProjectSettings settings
    ) =>
        [
            .. ProjectCheck
                .Run([.. files.Select(x => new ProjectFile(x.Path, x.Text))], settings)
                .Files.Where(x => x.Units.Diagnostics.Count > 0)
                .Select(x => x.Path),
        ];

    /// <summary>
    /// What the rules of units say of the units of the broken files: all that the generator may leave unsaid. A rule of
    /// a schema is not among them, wherever it is written.
    /// </summary>
    public static IReadOnlyList<string> OfTheUnitsOfBrokenFiles(
        IReadOnlyList<(string Path, string Text)> files,
        ProjectSettings settings
    )
    {
        var project = ProjectCheck.Run(
            [.. files.Select(x => new ProjectFile(x.Path, x.Text))],
            settings
        );

        var declared = EntityDeclarations.FirstOfEach(project.Files.Select(x => x.Schema)).ToList();

        var entities = EntitiesWithViews.Of(declared, settings);
        var broken = project.Files.Where(x => x.Units.Diagnostics.Count > 0).ToList();

        var judged = broken.SelectMany(x =>
            QueryJudge
                .Judge(QueryFile.Of(x.Path, x.Units), entities)
                .Diagnostics.Concat(
                    MutationJudge.Judge(CommandFile.Of(x.Path, x.Units), entities).Diagnostics
                )
        );

        var named = NamespaceUnits
            .Of(
                project.Files.Select(x => UnitDeclarations.Of(x.Path, x.Units)),
                declared.Select(DeclaredEntities.Placed),
                settings
            )
            .SelectMany(x => x.Problems())
            .Where(x => broken.Any(file => file.Path == x.Location?.FilePath));

        return Sorted(judged.Concat(named).Select(Line));
    }

    public static string Line(DiagnosticInfo diagnostic)
    {
        // What is of the project has no place, which the generator says as an empty one.
        var place = diagnostic.Location ?? new LocationInfo(string.Empty, default, default);

        return Line(
            diagnostic.Descriptor.Id,
            diagnostic.Descriptor.DefaultSeverity.ToString(),
            diagnostic.Message,
            place.FilePath,
            $"{place.TextSpan.Start}+{place.TextSpan.Length}",
            $"{place.LineSpan.Start.Line},{place.LineSpan.Start.Character}-{place.LineSpan.End.Line},{place.LineSpan.End.Character}"
        );
    }

    private static string Line(params string[] parts) => string.Join(" | ", parts);

    private static List<string> Sorted(IEnumerable<string> lines) =>
        [.. lines.Order(StringComparer.Ordinal)];

    private sealed class Given(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(text);
    }

    private sealed class Settings(ProjectSettings settings) : AnalyzerConfigOptionsProvider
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
                    [$"build_property.{TypeAccessibilities.PropertyName}"] =
                        settings.Accessibility.ToString(),
                    [$"build_property.{TargetDatabases.HandedOverPropertyName}"] =
                        settings.DatabasesProblem switch
                        {
                            DatabasesProblem.Missing or DatabasesProblem.Renamed => "",
                            DatabasesProblem.Unrecognized => "MySql",
                            _ => TargetDatabases.Written(settings.Database).Replace(';', '|'),
                        },
                    [$"build_property.{TargetDatabases.FormerPropertyName}"] =
                        settings.DatabasesProblem == DatabasesProblem.Renamed
                            ? TargetDatabases.Written(settings.Database)
                            : null,
                }
            );

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Values.Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
            settings.LinkOf(textFile.Path) is { } link
                ? new Values(
                    new Dictionary<string, string?>
                    {
                        ["build_metadata.AdditionalFiles.Link"] = link,
                    }
                )
                : Values.Empty;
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
