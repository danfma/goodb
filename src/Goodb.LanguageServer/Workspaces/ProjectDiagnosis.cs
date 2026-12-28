using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Projects;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Replay;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>
/// What the library says of the files of one project, kept until one of them is another. The migrations have rules of
/// their own, and are kept apart: an edit of an entity does not replay them.
/// </summary>
internal sealed class ProjectDiagnosis
{
    private readonly string _name;
    private readonly ProjectSettings _settings;
    private readonly AnalysisGuard _guard;

    private IReadOnlyList<Document> _sources = [];
    private IReadOnlyList<Document> _migrations = [];
    private IReadOnlyList<DiagnosticInfo> _sourceProblems = [];
    private IReadOnlyList<DiagnosticInfo> _migrationProblems = [];
    private CheckedProject? _checked;
    private NameIndex _names = new();
    private ProjectAnalysis _last = ProjectAnalysis.Empty;

    private ProjectDiagnosis(string name, ProjectSettings settings, AnalysisGuard guard)
    {
        _name = name;
        _settings = settings;
        _guard = guard;
    }

    /// <param name="sources">The files with entities and units.</param>
    /// <param name="migrations">The migrations and their lock.</param>
    /// <param name="cancellationToken">Cancelled when what is asked here is of no use any more.</param>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public ProjectAnalysis Analyze(
        IReadOnlyList<Document> sources,
        IReadOnlyList<Document> migrations,
        CancellationToken cancellationToken
    )
    {
        var areSourcesKept = sources.SequenceEqual(_sources);
        var areMigrationsKept = migrations.SequenceEqual(_migrations);

        if (areSourcesKept && areMigrationsKept)
        {
            return _last;
        }

        var (checkedSources, names, sourceProblems) = areSourcesKept
            ? (_checked, _names, _sourceProblems)
            : CheckSources(sources, cancellationToken);

        var migrationProblems = areMigrationsKept
            ? _migrationProblems
            : ProblemsOfMigrations(migrations, cancellationToken);

        // Kept only once both are known: a diagnosis that is given up in between leaves all as the last one left it.
        (_sources, _checked, _names, _sourceProblems) = (
            sources,
            checkedSources,
            names,
            sourceProblems
        );
        (_migrations, _migrationProblems) = (migrations, migrationProblems);

        _last = new ProjectAnalysis(
            [
                .. DiagnosisOf(sources, sourceProblems, SourcePathOf),
                .. DiagnosisOf(migrations, migrationProblems, x => x.Uri.Path),
            ],
            SourcesOf(sources, checkedSources, names)
        );

        return _last;
    }

    private List<AnalyzedSource> SourcesOf(
        IReadOnlyList<Document> sources,
        CheckedProject? project,
        NameIndex names
    )
    {
        // Two spellings of one file are one path, and the first is the one that was read.
        var files = sources
            .DistinctBy(SourcePathOf, StringComparer.Ordinal)
            .ToDictionary(SourcePathOf, StringComparer.Ordinal);

        return
        [
            .. sources.Select(x => new AnalyzedSource(
                x,
                SourcePathOf(x),
                project,
                names,
                files,
                _settings
            )),
        ];
    }

    // With no result when the library fails: what is said then is that it did.
    private (
        CheckedProject? Checked,
        NameIndex Names,
        IReadOnlyList<DiagnosticInfo> Problems
    ) CheckSources(IReadOnlyList<Document> sources, CancellationToken cancellationToken) =>
        _guard.Run(
            _name,
            () =>
            {
                // Every file has its names, which a reference may be in; what is shown of a declaration is of the open
                // documents alone, for requests are of them, and one that is opened or closed is another document.
                var open = sources.Where(x => x.IsOpen).Select(SourcePathOf).ToHashSet();
                var names = new NameIndex(describes: open.Contains);

                var project = ProjectCheck.Run(
                    [.. sources.Select(x => new ProjectFile(SourcePathOf(x), x.Text.Content))],
                    _settings,
                    names,
                    cancellationToken
                );

                return ((CheckedProject?)project, names, Placed(project.Diagnostics, sources));
            },
            failure =>
                (
                    null,
                    new NameIndex(),
                    AnalysisFailure.InEach(sources.Select(SourcePathOf), failure)
                )
        );

    // What is of the project as a whole has no place in the protocol: it is said at the start of its first source.
    private static IReadOnlyList<DiagnosticInfo> Placed(
        IReadOnlyList<DiagnosticInfo> problems,
        IReadOnlyList<Document> sources
    )
    {
        if (sources.Count == 0)
        {
            return problems;
        }

        var start = new LocationInfo(
            sources.Select(SourcePathOf).Min(StringComparer.Ordinal)!,
            default,
            default
        );

        return [.. problems.Select(x => x.Location is null ? x with { Location = start } : x)];
    }

    private IReadOnlyList<DiagnosticInfo> ProblemsOfMigrations(
        IReadOnlyList<Document> migrations,
        CancellationToken cancellationToken
    ) =>
        migrations.Count == 0
            ? []
            : _guard.Run(
                _name,
                () =>
                    MigrationCheck.Run(
                        [
                            .. migrations.Select(x => new MigrationDirectoryFile(
                                x.Uri.Path,
                                x.Text.Content
                            )),
                        ],
                        _settings,
                        cancellationToken
                    ),
                failure => AnalysisFailure.InEach(migrations.Select(x => x.Uri.Path), failure)
            );

    public static ProjectDiagnosis Of(ProjectBuild project, AnalysisGuard guard) =>
        new(project.Folder, project.Settings, guard);

    /// <summary>The diagnosis of a file that no project holds.</summary>
    public static ProjectDiagnosis OfLoneFile(AnalysisGuard guard) =>
        new(
            string.Empty,
            new ProjectSettings(null, null, NamingConvention.SnakeCase, default),
            guard
        );

    // The library reads what is named as a source. A client may open as one what is not, as a file never saved.
    private static string SourcePathOf(Document source) =>
        source.Uri.Path.EndsWith(ProjectBuild.SourceExtension, StringComparison.Ordinal)
            ? source.Uri.Path
            : source.Uri.Path + ProjectBuild.SourceExtension;

    private static IEnumerable<DocumentDiagnosis> DiagnosisOf(
        IReadOnlyList<Document> documents,
        IReadOnlyList<DiagnosticInfo> problems,
        Func<Document, string> pathOf
    )
    {
        var byPath = problems.ToLookup(x => x.Location?.FilePath);

        return documents.Select(x => new DocumentDiagnosis(
            x,
            new EquatableArray<DiagnosticInfo>([.. byPath[pathOf(x)]])
        ));
    }
}
