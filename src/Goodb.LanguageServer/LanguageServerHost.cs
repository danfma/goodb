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
        using var diagnosing = new SessionDiagnosis(client, log, store);

        var session = new LanguageServerSession(
            MessageQueue.Over(new MessageReader(buffered, log)),
            client,
            log,
            diagnosing.Synchronize
        );

        var isGoodbye = session.Run();

        return isGoodbye;
    }
}
