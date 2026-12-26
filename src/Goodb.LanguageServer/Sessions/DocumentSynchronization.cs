using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Projects;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>Keeps the documents as the client has them, by its notifications.</summary>
/// <param name="diagnosis">Diagnoses what changes.</param>
/// <param name="encoding">What the client counts characters in.</param>
/// <param name="isDiskWatched">Whether the client tells when a file changes on the disk.</param>
internal sealed class DocumentSynchronization(
    DiagnosisThread diagnosis,
    PositionEncoding encoding,
    bool isDiskWatched
)
{
    private bool _isDiskWatched = isDiskWatched;
    private WorkspaceState _state = WorkspaceState.Empty;
    private WorkspaceState _diagnosed = WorkspaceState.Empty;

    /// <summary>Takes a notification; one that is not about documents changes nothing.</summary>
    /// <exception cref="MalformedMessageException">It lacks something, or is about a document that is not open.</exception>
    public void Take(string method, JsonValue parameters)
    {
        switch (method)
        {
            case "textDocument/didOpen":
                _state = Unwatched(
                    _state.With(DocumentParameters.ReadDocument(parameters)).Reopened()
                );

                break;
            case "textDocument/didChange":
                Change(parameters);

                break;
            case "textDocument/didClose":
                _state = Unwatched(
                    _state.Without(DocumentParameters.ReadIdentifier(parameters)).Reopened()
                );

                break;
            case "workspace/didChangeWatchedFiles":
                TakeDiskChanges(DocumentParameters.ReadDiskChanges(parameters));

                break;
        }
    }

    /// <summary>The client does not tell of the disk after all.</summary>
    public void LoseSightOfDisk()
    {
        _isDiskWatched = false;
        _state = _state.WithChangedDisk();
    }

    /// <summary>The open document of that name.</summary>
    public Document? Find(DocumentUri uri) => _state.Find(uri);

    /// <summary>Has a question answered from the analysis of the documents as they are now.</summary>
    public void Ask(ISnapshotQuestion question)
    {
        Diagnose();
        diagnosis.Ask(question);
    }

    /// <summary>Takes back the questions that are still waiting and that <paramref name="isWithdrawn"/>.</summary>
    public IReadOnlyList<ISnapshotQuestion> Withdraw(Predicate<ISnapshotQuestion> isWithdrawn) =>
        diagnosis.Withdraw(isWithdrawn);

    /// <summary>Has what changed diagnosed.</summary>
    public void Diagnose()
    {
        if (_state != _diagnosed)
        {
            diagnosis.Take(_state);
            _state = _state.HandedOver();
            _diagnosed = _state;
        }
    }

    // A file that is read by its name has the disk read again; of another only its coming or going may matter.
    private void TakeDiskChanges(List<DiskChange> changes)
    {
        if (changes.Any(x => WatchedNames.Holds(x.Uri.Path)))
        {
            _state = _state.WithChangedDisk();
        }

        _state = _state.WithMoved([
            .. changes.Where(x => x.HasMoved && !WatchedNames.Holds(x.Uri.Path)).Select(x => x.Uri),
        ]);
    }

    private void Change(JsonValue parameters)
    {
        var uri = DocumentParameters.ReadIdentifier(parameters);

        var document =
            _state.Find(uri) ?? throw new MalformedMessageException($"'{uri.Value}' is not open");

        try
        {
            _state = _state.With(
                document.With(
                    DocumentParameters.ReadVersion(parameters),
                    DocumentParameters.ReadChanges(parameters),
                    encoding
                )
            );
        }
        catch (MalformedMessageException)
        {
            // The client's text is not known any more, and the next edit would be over another one. Until it is opened
            // again the document counts as closed.
            _state = _state.Without(uri);

            throw;
        }
    }

    // A client that does not tell of the disk is about to look at a file, or just left one: a good time to look too.
    private WorkspaceState Unwatched(WorkspaceState state) =>
        _isDiskWatched ? state : state.WithChangedDisk();
}
