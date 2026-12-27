using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Sessions;

/// <summary>Keeps the documents as the client has them, by its notifications.</summary>
/// <param name="diagnosis">Diagnoses what changes.</param>
/// <param name="typing">Answers what is asked while one types.</param>
/// <param name="encoding">What the client counts characters in.</param>
/// <param name="isDiskWatched">Whether the client tells when a file changes on the disk.</param>
internal sealed class DocumentSynchronization(
    DiagnosisThread diagnosis,
    TypedTextThread typing,
    PositionEncoding encoding,
    bool isDiskWatched
)
{
    private bool _isDiskWatched = isDiskWatched;

    // Read by the threads that answer, to see whether the document that was asked about is still the one.
    private volatile WorkspaceState _state = WorkspaceState.Empty;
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
                _state = _state.WithChanged(DocumentParameters.ReadDiskChanges(parameters));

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

    /// <summary>
    /// Has a question answered: from the analysis of the documents as they are now; or, one that is asked while one
    /// types, from the last analysis of its document, when there is one.
    /// </summary>
    public void Ask(PendingRequest request)
    {
        Diagnose();

        request.WaitFor(diagnosis, typing);
    }

    /// <summary>Takes back the requests that are still waiting and that <paramref name="isWithdrawn"/>.</summary>
    public IReadOnlyList<PendingRequest> Withdraw(Func<PendingRequest, bool> isWithdrawn)
    {
        bool IsTaken(ISnapshotQuestion question) =>
            RequestOf(question) is { } request && isWithdrawn(request);

        return
        [
            .. diagnosis
                .Withdraw(IsTaken)
                .Concat(typing.Withdraw(IsTaken))
                .Select(x => RequestOf(x)!),
        ];
    }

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

    private static PendingRequest? RequestOf(ISnapshotQuestion question) =>
        question switch
        {
            PendingRequest request => request,
            AfterAnalysis waiting => waiting.Request,
            _ => null,
        };
}
