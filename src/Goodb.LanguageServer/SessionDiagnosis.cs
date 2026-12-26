using Goodb.LanguageServer.Logging;
using Goodb.LanguageServer.Projects;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Sessions;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer;

/// <summary>
/// The diagnosis of one session, which can only be put together once the client has said what it takes. It owns the
/// thread that it starts then.
/// </summary>
internal sealed class SessionDiagnosis(MessageWriter client, IServerLog log, IProjectStore store)
    : IDisposable
{
    private DiagnosisThread? _thread;

    public DocumentSynchronization Synchronize(ClientAgreement agreement)
    {
        var diagnosis = new WorkspaceDiagnosis(
            store,
            new AnalysisGuard(log),
            new ClientDiagnostics(client, agreement.Encoding)
        );

        _thread = DiagnosisThread.Start(diagnosis, log);

        return new DocumentSynchronization(_thread, agreement.Encoding, agreement.WatchesDisk);
    }

    public void Dispose() => _thread?.Dispose();
}
