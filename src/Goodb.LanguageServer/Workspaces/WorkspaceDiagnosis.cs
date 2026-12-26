using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Projects;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>
/// Diagnoses the projects of the open documents, and tells of what changed. A project stays when its last document is
/// closed, so that its problems do; it goes with its project file.
/// </summary>
internal sealed class WorkspaceDiagnosis(
    IProjectStore store,
    AnalysisGuard guard,
    IDiagnosticAudience audience
)
{
    private readonly ShownDiagnostics _shown = new(audience);

    private Dictionary<DocumentUri, ProjectFolder?> _projectsByFile = [];
    private Dictionary<ProjectFolder, SavedProject> _projects = [];
    private Dictionary<DocumentUri, ProjectDiagnosis> _alone = [];
    private DiskRevision? _lookedAt;

    /// <exception cref="OperationCanceledException">The token was cancelled, and nothing was told.</exception>
    public void Run(WorkspaceState state, CancellationToken cancellationToken)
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
        }

        _lookedAt = state.DiskRevision;

        var byProject = state.Open.ToLookup(ProjectOf);

        foreach (var folder in byProject.Select(x => x.Key).OfType<ProjectFolder>())
        {
            Load(folder);
        }

        // A project holds the files of the one inside it too, and each has its build.
        var found = _projects
            .Values.SelectMany(x => x.Diagnose(state.Open, cancellationToken))
            .Concat(DiagnoseAlone(byProject[null], cancellationToken))
            .GroupBy(x => x.Document.Uri)
            .Select(DocumentDiagnosis.Union)
            .ToList();

        // What was found is of an older text when an edit came meanwhile.
        cancellationToken.ThrowIfCancellationRequested();
        _shown.Show(found);
    }

    /// <summary>Forgets what it keeps between two states, but not what the audience was told.</summary>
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
    private IReadOnlyList<DocumentDiagnosis> DiagnoseAlone(
        IEnumerable<Document> open,
        CancellationToken cancellationToken
    )
    {
        var documents = open.Where(x => !MigrationDirectoryFile.IsOne(x.Uri.Path)).ToList();

        _alone = documents.ToDictionary(
            x => x.Uri,
            x => _alone.GetValueOrDefault(x.Uri) ?? ProjectDiagnosis.OfLoneFile(guard)
        );

        return [.. documents.SelectMany(x => _alone[x.Uri].Diagnose([x], [], cancellationToken))];
    }
}
