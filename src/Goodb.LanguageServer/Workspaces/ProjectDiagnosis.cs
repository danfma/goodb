using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Projects;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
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
    private IReadOnlyList<DocumentDiagnosis> _last = [];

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
    public IReadOnlyList<DocumentDiagnosis> Diagnose(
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

        var sourceProblems = areSourcesKept
            ? _sourceProblems
            : ProblemsOfSources(sources, cancellationToken);

        var migrationProblems = areMigrationsKept
            ? _migrationProblems
            : ProblemsOfMigrations(migrations, cancellationToken);

        // Kept only once both are known: a diagnosis that is given up in between leaves all as the last one left it.
        (_sources, _sourceProblems) = (sources, sourceProblems);
        (_migrations, _migrationProblems) = (migrations, migrationProblems);
        _last =
        [
            .. DiagnosisOf(sources, sourceProblems, SourcePathOf),
            .. DiagnosisOf(migrations, migrationProblems, x => x.Uri.Path),
        ];

        return _last;
    }

    private IReadOnlyList<DiagnosticInfo> ProblemsOfSources(
        IReadOnlyList<Document> sources,
        CancellationToken cancellationToken
    ) =>
        _guard.Run(
            _name,
            () =>
                ProjectCheck
                    .Run(
                        [.. sources.Select(x => new ProjectFile(SourcePathOf(x), x.Text.Content))],
                        _settings,
                        cancellationToken
                    )
                    .Diagnostics,
            failure => AnalysisFailure.InEach(sources.Select(SourcePathOf), failure)
        );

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
