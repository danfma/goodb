using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Projects;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>A project: its files on the disk, and over them those that the client has open.</summary>
internal sealed class SavedProject
{
    private readonly IProjectStore _store;
    private readonly AnalysisGuard _guard;

    private ProjectBuild _build;
    private ProjectDiagnosis _diagnosis;
    private Dictionary<DocumentUri, Document> _files = [];

    private SavedProject(ProjectBuild build, IProjectStore store, AnalysisGuard guard)
    {
        _build = build;
        _store = store;
        _guard = guard;
        _diagnosis = ProjectDiagnosis.Of(build, guard);
    }

    /// <summary>Reads the settings and the files from the disk; one with the text it had is the same document.</summary>
    public void Reload()
    {
        var build = _store.BuildOf(_build.Folder);

        if (build != _build)
        {
            _build = build;
            _diagnosis = ProjectDiagnosis.Of(build, _guard);
        }

        _files = _store
            .FilesOf(_build)
            .Select(x => (Path: x, Text: _store.Read(x)))
            .Where(x => x.Text is not null)
            .Select(x => Kept(Document.OnDisk(x.Path, x.Text!)))
            .ToDictionary(x => x.Uri);
    }

    /// <summary>Reads one file again, if it is of the project.</summary>
    public void Reload(DocumentUri uri)
    {
        if (_build.RoleOf(uri.Path) is null)
        {
            return;
        }

        if (_store.Read(uri.Path) is { } text)
        {
            _files[uri] = Kept(Document.OnDisk(uri.Path, text));
        }
        else
        {
            _files.Remove(uri);
        }
    }

    /// <summary>
    /// Whether something that came or went may change what the project holds: files of it were below, or it is a folder
    /// whose files the build would take.
    /// </summary>
    public bool IsReachedBy(string path)
    {
        var below = path + Path.DirectorySeparatorChar;

        return _files.Keys.Any(x =>
                x.Path == path || x.Path.StartsWith(below, StringComparison.Ordinal)
            ) || (_store.IsFolder(path) && _build.TakesFilesOf(path));
    }

    /// <summary>Forgets everything but its folder. It has no files until it is loaded again.</summary>
    public void StartOver()
    {
        _diagnosis = ProjectDiagnosis.Of(_build, _guard);
        _files = [];
    }

    /// <param name="open">The open documents, saved or not; those of other projects are passed over.</param>
    /// <param name="cancellationToken">Cancelled when what is asked here is of no use any more.</param>
    public IReadOnlyList<DocumentDiagnosis> Diagnose(
        IEnumerable<Document> open,
        CancellationToken cancellationToken
    )
    {
        var documents = new Dictionary<DocumentUri, Document>(_files);

        foreach (var document in open)
        {
            documents.Remove(document.Uri);
            documents.Add(document.Uri, document);
        }

        var byRole = documents
            .Values.OrderBy(x => x.Uri.Path, StringComparer.Ordinal)
            .ToLookup(x => _build.RoleOf(x.Uri.Path));

        IReadOnlyList<Document> migrations = _build.ChecksMigrations
            ? [.. byRole[ProjectFileRole.Migration]]
            : [];

        return _diagnosis.Diagnose(
            [.. byRole[ProjectFileRole.Source]],
            migrations,
            cancellationToken
        );
    }

    private Document Kept(Document read) =>
        _files.GetValueOrDefault(read.Uri) is { } known && known.Text.Content == read.Text.Content
            ? known
            : read;

    /// <summary>A project that is not read yet.</summary>
    public static SavedProject In(ProjectFolder folder, IProjectStore store, AnalysisGuard guard) =>
        new(store.BuildOf(folder), store, guard);
}
