using Goodb.LanguageServer.Logging;
using Goodb.LanguageServer.Projects;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Sessions;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer;

/// <summary>
/// The diagnosis of one session, which can only be put together once the client has said what it takes. It owns the
/// threads that it starts then.
/// </summary>
internal sealed class SessionDiagnosis(
    MessageWriter client,
    IServerLog log,
    IProjectStore store,
    IReadOnlyList<ILanguageRequest> requests
) : IDisposable
{
    private DiagnosisThread? _thread;
    private TypedTextThread? _typing;

    public DocumentSynchronization Synchronize(ClientAgreement agreement)
    {
        var diagnosis = new WorkspaceDiagnosis(
            store,
            new AnalysisGuard(log),
            new ClientDiagnostics(client, agreement.Encoding),
            new DiskSight(
                agreement.OpenFolders,
                agreement is { WatchesDisk: true, TakesRelativePatterns: true }
                    ? new ClientOutsideWatch(client)
                    : null
            )
        );

        var followers = requests.OfType<ISnapshotFollower>().ToList();

        _thread = DiagnosisThread.Start(
            diagnosis,
            log,
            snapshot => followers.ForEach(x => x.Follow(snapshot, client))
        );

        var diagnosing = _thread;
        _typing = TypedTextThread.Start(() => diagnosing.Latest, log);

        return new DocumentSynchronization(
            diagnosing,
            _typing,
            agreement.Encoding,
            agreement.WatchesDisk
        );
    }

    public void Dispose()
    {
        _typing?.Dispose();
        _thread?.Dispose();
    }
}
