using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Sessions;
using Goodb.LanguageServer.Storage;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer;

/// <summary>Puts the server together over the two streams of a client.</summary>
internal static class LanguageServerHost
{
    private const int InputBufferSize = 16 * 1024;

    /// <summary>Serves the client until it leaves.</summary>
    /// <returns>Whether it said that it would, with <c>shutdown</c>.</returns>
    public static bool Run(Stream input, Stream output)
    {
        var client = new MessageWriter(output);
        var log = new ClientLog(client);
        var store = new FileSystemProjectStore(log);
        var buffered = new BufferedStream(input, InputBufferSize);
        DiagnosisThread? diagnosing = null;

        var session = new LanguageServerSession(
            MessageQueue.Over(new MessageReader(buffered, log)),
            client,
            log,
            agreement =>
            {
                var diagnosis = new WorkspaceDiagnosis(
                    store,
                    new AnalysisGuard(log),
                    new ClientDiagnostics(client, agreement.Encoding)
                );

                diagnosing = DiagnosisThread.Start(diagnosis, log);

                return new DocumentSynchronization(
                    diagnosing,
                    agreement.Encoding,
                    agreement.WatchesDisk
                );
            }
        );

        var isGoodbye = session.Run();
        diagnosing?.Dispose();

        return isGoodbye;
    }
}
