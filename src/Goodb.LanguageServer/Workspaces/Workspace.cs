using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Projects;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>
/// The projects of the open documents, and the texts of each. A project stays when its last document is closed, so that
/// its problems do; it goes with its project file.
/// </summary>
internal sealed class Workspace(IProjectStore store, AnalysisGuard guard, DiskSight sight)
{
    // Kept apart from those that are loaded: one without an open document would be asked for by nothing else.
    private readonly HashSet<ProjectFolder> _failed = [];

    private Dictionary<DocumentUri, ProjectFolder?> _projectsByFile = [];
    private Dictionary<ProjectFolder, SavedProject> _projects = [];
    private Dictionary<DocumentUri, ProjectDiagnosis> _alone = [];

    private Revision? _lookedAt;
    private Revision? _lookedAtOpenings;

    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public WorkspaceSnapshot Analyze(WorkspaceState state, CancellationToken cancellationToken)
    {
        var changes = new WorkspaceChanges(
            IsDiskChanged: state.DiskRevision != _lookedAt,
            IsReopened: state.Openings != _lookedAtOpenings,
            MayMoveProjects: state.Changed.Any(MayMoveProjects)
        );

        // The folder of a project that failed may be gone, without a word of the client.
        if (
            changes.IsDiskChanged
            || changes.IsReopened
            || changes.MayMoveProjects
            || _failed.Count > 0
        )
        {
            _projectsByFile = [];
        }

        var owners = state.Open.ToDictionary(x => x.Uri, OwnerOf);
        var analyses = AnalyzeProjects(state, owners, changes, cancellationToken);

        var alone = AnalyzeAlone(
            state.Open.Where(x => owners[x.Uri] is Owner.None),
            cancellationToken
        );

        var failed = state
            .Open.Select(x =>
                owners[x.Uri] is Owner.Unknown unknown ? FailedAnalysis([x], unknown.Failure) : null
            )
            .OfType<ProjectAnalysis>();

        // Only now, so that what is given up in between is looked at again.
        _lookedAt = state.DiskRevision;
        _lookedAtOpenings = state.Openings;

        var sources = new Dictionary<DocumentUri, AnalyzedSource>();

        // A project holds the files of the one inside it too, and each has its build.
        var found = analyses
            .Values.Concat(alone)
            .Concat(failed)
            .SelectMany(x => x.Diagnoses)
            .GroupBy(x => x.Document.Uri)
            .Select(DocumentDiagnosis.Union)
            .ToList();

        foreach (var (folder, analysis) in analyses)
        {
            var own = analysis.Sources.Where(x =>
                x.Document.IsOpen && owners.GetValueOrDefault(x.Document.Uri)?.Is(folder) == true
            );

            foreach (var source in own)
            {
                sources.Add(source.Document.Uri, source);
            }
        }

        foreach (var source in alone.SelectMany(x => x.Sources))
        {
            sources.Add(source.Document.Uri, source);
        }

        return new WorkspaceSnapshot(found, sources);
    }

    /// <summary>Forgets what it keeps between two states.</summary>
    public void StartOver()
    {
        _lookedAt = null;
        _alone = [];

        foreach (var project in _projects.Values)
        {
            project.StartOver();
        }
    }

    // Each project on its own: what fails in one is told of its documents and stops no other.
    private Dictionary<ProjectFolder, ProjectAnalysis> AnalyzeProjects(
        WorkspaceState state,
        IReadOnlyDictionary<DocumentUri, Owner> owners,
        WorkspaceChanges changes,
        CancellationToken cancellationToken
    )
    {
        var folders = _projects
            .Keys.Union(_failed)
            .Union(owners.Values.OfType<Owner.Project>().Select(x => x.Folder))
            .ToList();

        var analyses = new Dictionary<ProjectFolder, ProjectAnalysis>();

        foreach (var folder in folders)
        {
            var analysis = guard.Run(
                folder,
                () => AnalyzeProject(folder, state, changes, cancellationToken),
                failure =>
                {
                    // Loaded again, as new, by the next diagnosis.
                    _projects.Remove(folder);
                    _failed.Add(folder);

                    return FailedAnalysis(state.Open.Where(x => owners[x.Uri].Is(folder)), failure);
                }
            );

            if (analysis is not null)
            {
                analyses.Add(folder, analysis);
            }
        }

        return analyses;
    }

    // Null when the project file is gone, and the project with it.
    private ProjectAnalysis? AnalyzeProject(
        ProjectFolder folder,
        WorkspaceState state,
        WorkspaceChanges changes,
        CancellationToken cancellationToken
    )
    {
        if (UpToDate(folder, state, changes) is not { } project)
        {
            return null;
        }

        // What the client has to be asked to watch is asked for as soon as a project is known.
        sight.EnsureWatched(project.Build);

        return project.Analyze(state.Open, cancellationToken);
    }

    // The project of the folder as the disk and the client have it now; null when its project file is gone.
    private SavedProject? UpToDate(
        ProjectFolder folder,
        WorkspaceState state,
        WorkspaceChanges changes
    )
    {
        if (_failed.Contains(folder) && store.NearestProject(folder.Path) != folder)
        {
            _failed.Remove(folder);

            return null;
        }

        if (!_projects.TryGetValue(folder, out var known))
        {
            return Load(folder);
        }

        if (
            (changes.IsDiskChanged || changes.MayMoveProjects)
            && store.NearestProject(folder.Path) != folder
        )
        {
            _projects.Remove(folder);

            return null;
        }

        if (changes.IsDiskChanged)
        {
            known.Reload();
        }
        else
        {
            LookAgain(known, state, changes.IsReopened);
        }

        return known;
    }

    private SavedProject Load(ProjectFolder folder)
    {
        var loaded = SavedProject.In(folder, store, guard);
        loaded.Reload();
        _projects.Add(folder, loaded);
        _failed.Remove(folder);

        return loaded;
    }

    // The text on the disk counts for a closed document, and the client may not have told that it was saved. What the
    // client does not tell of is read again when it opens or closes one. A shared file that appears is told of by nobody.
    private void LookAgain(SavedProject project, WorkspaceState state, bool isReopened)
    {
        foreach (var uri in state.Closed)
        {
            project.Reload(uri);
        }

        foreach (var change in state.Changed)
        {
            project.LookAt(change);
        }

        if (!isReopened)
        {
            return;
        }

        if (sight.EnsureWatched(project.Build))
        {
            project.ReloadIfRebuilt();
        }
        else
        {
            project.Reload();
        }
    }

    // A project file that came, went or says another thing; or a folder that did, with files of a project below it.
    private bool MayMoveProjects(DiskChange change) =>
        ProjectBuild.IsProjectFile(change.Uri.Path)
        || (
            change.HasMoved
            && !WatchedNames.Holds(change.Uri.Path)
            && _projects.Values.Any(x => x.IsReachedBy(change.Uri.Path))
        );

    private Owner OwnerOf(Document document) =>
        guard.Run<Owner>(
            document.Uri.Path,
            () => ProjectOf(document) is { } folder ? new Owner.Project(folder) : new Owner.None(),
            failure => new Owner.Unknown(failure)
        );

    private ProjectFolder? ProjectOf(Document document)
    {
        if (!document.Uri.IsFile)
        {
            return null;
        }

        if (!_projectsByFile.TryGetValue(document.Uri, out var project))
        {
            project = NearestTaking(document.Uri.Path);
            _projectsByFile.Add(document.Uri, project);
        }

        return project;
    }

    // The nearest project may pass over a file that one above it takes: only the topmost bin and obj are left out.
    private ProjectFolder? NearestTaking(string path)
    {
        var folder = Path.GetDirectoryName(path);

        while (folder is not null && store.NearestProject(folder) is { } project)
        {
            if (store.BuildOf(project).RoleOf(path) is not null)
            {
                return project;
            }

            folder = Path.GetDirectoryName(project.Path);
        }

        return null;
    }

    private static ProjectAnalysis FailedAnalysis(
        IEnumerable<Document> documents,
        DiagnosticInfo failure
    )
    {
        var diagnoses = documents.Select(x => new DocumentDiagnosis(
            x,
            new EquatableArray<DiagnosticInfo>([.. AnalysisFailure.InEach([x.Uri.Path], failure)])
        ));

        return new ProjectAnalysis([.. diagnoses], []);
    }

    // A migration by itself cannot be judged.
    private IReadOnlyList<ProjectAnalysis> AnalyzeAlone(
        IEnumerable<Document> open,
        CancellationToken cancellationToken
    )
    {
        var documents = open.Where(x => !MigrationDirectoryFile.IsOne(x.Uri.Path)).ToList();

        _alone = documents.ToDictionary(
            x => x.Uri,
            x => _alone.GetValueOrDefault(x.Uri) ?? ProjectDiagnosis.OfLoneFile(guard)
        );

        return [.. documents.Select(x => _alone[x.Uri].Analyze([x], [], cancellationToken))];
    }

    // What changed since the last analysis that was not given up.
    private readonly record struct WorkspaceChanges(
        bool IsDiskChanged,
        bool IsReopened,
        bool MayMoveProjects
    );

    // Which project an open document is of: one, none, or not known, for finding out failed.
    private abstract record Owner
    {
        public bool Is(ProjectFolder folder) => this is Project project && project.Folder == folder;

        public sealed record Project(ProjectFolder Folder) : Owner;

        public sealed record None : Owner;

        public sealed record Unknown(DiagnosticInfo Failure) : Owner;
    }
}
