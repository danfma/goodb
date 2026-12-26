using System.Text;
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

    public ProjectBuild Build => _build;

    /// <summary>Reads the project again, when its settings are others now.</summary>
    public void ReloadIfRebuilt()
    {
        if (_store.BuildOf(_build.Folder) != _build)
        {
            Reload();
        }
    }

    /// <summary>Reads the settings and the files from the disk; one with the text it had is the same document.</summary>
    public void Reload()
    {
        Take(_store.BuildOf(_build.Folder));

        if (!_build.TakesDefaultItems)
        {
            _files = [];

            return;
        }

        var listing = _store.FilesOf(_build);
        var unseen = _files.Keys.Select(x => x.Path).Where(listing.MayHold);

        _files = listing
            .Files.Union(unseen)
            .Select(ReadAgain)
            .OfType<Document>()
            .ToDictionary(x => x.Uri);
    }

    /// <summary>Reads what a change of the disk may have changed of the project, and nothing else.</summary>
    public void LookAt(DiskChange change)
    {
        var path = change.Uri.Path;

        if (_build.IsSetBy(path))
        {
            ReloadIfRebuilt();
        }
        else if (WatchedNames.Holds(path))
        {
            Reload(change.Uri);
        }
        else if (change.HasMoved && IsReachedBy(path))
        {
            // A folder that came or went.
            Reload();
        }
    }

    /// <summary>Reads one file again, if it is of the project.</summary>
    public void Reload(DocumentUri uri)
    {
        if (_build.RoleOf(uri.Path) is null)
        {
            return;
        }

        // A file that is listed by another spelling of its name stays under the one that is listed.
        var path = ListedSpellingOf(uri.Path)?.Path ?? uri.Path;
        ForgetRenamedSpellingsOf(path);

        if (ReadAgain(path) is { } read)
        {
            _files[read.Uri] = read;
        }
        else
        {
            _files.Remove(DocumentUri.OfFile(path));
        }
    }

    /// <summary>
    /// Whether something that came or went may change what the project holds: files of it were below, or it is a folder
    /// whose files the build would take.
    /// </summary>
    public bool IsReachedBy(string path)
    {
        var below = path + Path.DirectorySeparatorChar;

        return !_build.PassesOver(path)
            && (
                _files.Keys.Any(x =>
                    x.Path == path || x.Path.StartsWith(below, StringComparison.Ordinal)
                ) || (_build.TakesFilesOf(path) && _store.IsFolder(path))
            );
    }

    /// <summary>Forgets everything but its folder. It has no files until it is loaded again.</summary>
    public void StartOver()
    {
        _diagnosis = ProjectDiagnosis.Of(_build, _guard);
        _files = [];
    }

    /// <param name="open">The open documents, saved or not; those of other projects are passed over.</param>
    /// <param name="cancellationToken">Cancelled when what is asked here is of no use any more.</param>
    public ProjectAnalysis Analyze(IEnumerable<Document> open, CancellationToken cancellationToken)
    {
        if (!_build.TakesDefaultItems)
        {
            return NotJudged(open);
        }

        var documents = new Dictionary<DocumentUri, Document>(_files);

        foreach (var document in open)
        {
            if (ListedSpellingOf(document.Uri.Path) is { } listed)
            {
                documents.Remove(listed);
            }

            documents.Remove(document.Uri);
            documents.Add(document.Uri, document);
        }

        var byRole = documents
            .Values.OrderBy(x => x.Uri.Path, StringComparer.Ordinal)
            .ToLookup(x => _build.RoleOf(x.Uri.Path));

        var judged = _build.ChecksMigrations ? byRole[ProjectFileRole.Migration] : [];

        return _diagnosis.Analyze(
            [.. byRole[ProjectFileRole.Source]],
            [.. judged],
            cancellationToken
        );
    }

    // The name under which the listing has a file that the disk also answers to under this one: macOS takes an accent
    // written in one code point or in two for the same name, and an editor may write it otherwise than the disk lists it.
    // The disk is asked, not the names normalized: with invariant globalization they cannot be.
    private DocumentUri? ListedSpellingOf(string path)
    {
        if (_files.ContainsKey(DocumentUri.OfFile(path)))
        {
            return null;
        }

        // Only what may be the same name has the disk asked, which is at every analysis.
        var candidates = _files.Keys.Where(x => MayBeOneName(x.Path, path)).ToList();

        // A file that is listed by this very name is no other spelling of one.
        if (candidates.Count == 0 || _store.Lists(path) || _store.Read(path).Text is not { } text)
        {
            return null;
        }

        return candidates
            .Where(x => _store.Read(x.Path).Text == text)
            .Select(x => (DocumentUri?)x)
            .FirstOrDefault();
    }

    // A rename of the case or of the writing of an accent alone leaves a disk that takes both for one name answering to
    // the old one, which it no longer lists.
    private void ForgetRenamedSpellingsOf(string path)
    {
        var others = _files.Keys.Where(x => x.Path != path && MayBeOneName(x.Path, path)).ToList();

        if (others.Count == 0 || !_store.Lists(path))
        {
            return;
        }

        foreach (var renamed in others.Where(x => !_store.Lists(x.Path)))
        {
            _files.Remove(renamed);
        }
    }

    // Folder by folder, the same name, or one that the disk may take for the same: only its case or what is not ASCII
    // may differ.
    private static bool MayBeOneName(string listed, string named)
    {
        var listedNames = listed.Split(Path.DirectorySeparatorChar);
        var names = named.Split(Path.DirectorySeparatorChar);

        return listedNames.Length == names.Length
            && listedNames
                .Zip(names)
                .All(x =>
                    string.Equals(x.First, x.Second, StringComparison.OrdinalIgnoreCase)
                    || !Ascii.IsValid(x.First)
                    || !Ascii.IsValid(x.Second)
                );
    }

    // Its open documents are answered with nothing: judged alone they would be told of names that the project declares.
    private ProjectAnalysis NotJudged(IEnumerable<Document> open) =>
        new(
            [
                .. open.Where(x => _build.RoleOf(x.Uri.Path) is not null)
                    .Select(x => new DocumentDiagnosis(x, default)),
            ],
            []
        );

    private void Take(ProjectBuild build)
    {
        if (build != _build)
        {
            _build = build;
            _diagnosis = ProjectDiagnosis.Of(build, _guard);
        }
    }

    // The document that the file is now: the one there was, when it has the same text or cannot be read.
    private Document? ReadAgain(string path)
    {
        var saved = _store.Read(path);
        var known = _files.GetValueOrDefault(DocumentUri.OfFile(path));

        if (saved.IsUnreadable || known?.Text.Content == saved.Text)
        {
            return known;
        }

        return saved.Text is { } text ? Document.OnDisk(path, text) : null;
    }

    /// <summary>A project that is not read yet.</summary>
    public static SavedProject In(ProjectFolder folder, IProjectStore store, AnalysisGuard guard) =>
        new(store.BuildOf(folder), store, guard);
}
