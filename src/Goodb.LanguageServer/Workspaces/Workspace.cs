using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Projects;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>
/// The projects of the open documents, and the texts of each. A project stays when its last document is closed, so that
/// its problems do; it goes with its project file.
/// </summary>
internal sealed class Workspace(IProjectStore store, AnalysisGuard guard, DiskSight sight)
{
    private Dictionary<DocumentUri, ProjectFolder?> _projectsByFile = [];
    private Dictionary<ProjectFolder, SavedProject> _projects = [];
    private Dictionary<DocumentUri, ProjectDiagnosis> _alone = [];
    private Revision? _lookedAt;
    private Revision? _lookedAtOpenings;

    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public WorkspaceSnapshot Analyze(WorkspaceState state, CancellationToken cancellationToken)
    {
        if (
            state.DiskRevision != _lookedAt
            || state.Moved.Any(x => _projects.Values.Any(project => project.IsReachedBy(x.Path)))
        )
        {
            Reload();
        }
        else
        {
            LookAtClosed(state.Closed);

            if (state.Openings != _lookedAtOpenings)
            {
                LookAtUnseen();
            }
        }

        _lookedAt = state.DiskRevision;
        _lookedAtOpenings = state.Openings;

        var byProject = state.Open.ToLookup(ProjectOf);

        foreach (var folder in byProject.Select(x => x.Key).OfType<ProjectFolder>())
        {
            Load(folder);
        }

        // What the client has to be asked to watch is asked for as soon as a project is known.
        foreach (var project in _projects.Values)
        {
            sight.Sees(project.Build);
        }

        var analyses = _projects.ToDictionary(
            x => x.Key,
            x => x.Value.Analyze(state.Open, cancellationToken)
        );

        var alone = AnalyzeAlone(byProject[null], cancellationToken);
        var sources = new Dictionary<DocumentUri, AnalyzedSource>();

        // A project holds the files of the one inside it too, and each has its build.
        var found = analyses
            .Values.Concat(alone)
            .SelectMany(x => x.Diagnoses)
            .GroupBy(x => x.Document.Uri)
            .Select(DocumentDiagnosis.Union)
            .ToList();

        foreach (var (folder, analysis) in analyses)
        {
            var own = analysis.Sources.Where(x =>
                x.Document.IsOpen && ProjectOf(x.Document) == folder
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

    private void Reload()
    {
        _projectsByFile = [];

        _projects = _projects.Where(x => store.NearestProject(x.Key.Path) == x.Key).ToDictionary();

        foreach (var project in _projects.Values)
        {
            project.Reload();
        }
    }

    // The text on the disk counts for them from now on, and the client may not have told that it was saved.
    private void LookAtClosed(IEnumerable<DocumentUri> closed)
    {
        foreach (var uri in closed)
        {
            foreach (var project in _projects.Values)
            {
                project.Reload(uri);
            }
        }
    }

    // What the client does not tell of is read again when it opens or closes a document. The shared file that is not
    // there yet is told of by nobody.
    private void LookAtUnseen()
    {
        _projectsByFile = [];

        foreach (var project in _projects.Values)
        {
            if (sight.Sees(project.Build))
            {
                project.ReloadIfRebuilt();
            }
            else
            {
                project.Reload();
            }
        }
    }

    private void Load(ProjectFolder folder)
    {
        if (_projects.ContainsKey(folder))
        {
            return;
        }

        var project = SavedProject.In(folder, store, guard);
        project.Reload();
        _projects.Add(folder, project);
    }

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
}
