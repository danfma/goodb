using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Requests;
using Goodb.LanguageServer.Requests.Completions;
using Goodb.LanguageServer.Requests.Definitions;
using Goodb.LanguageServer.Requests.Highlights;
using Goodb.LanguageServer.Requests.Hovers;
using Goodb.LanguageServer.Requests.References;
using Goodb.LanguageServer.Requests.SemanticTokens;
using Goodb.LanguageServer.Requests.Symbols;
using Goodb.LanguageServer.Sessions;
using Goodb.LanguageServer.Storage;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer;

/// <summary>Puts the server together over the two streams of a client.</summary>
internal static class LanguageServerHost
{
    private const int InputBufferSize = 16 * 1024;

    /// <summary>Serves the client until it leaves.</summary>
    /// <param name="input">What the client writes.</param>
    /// <param name="output">What it reads.</param>
    /// <param name="requests">The requests about documents that are taken; those of the server when none are given.</param>
    /// <returns>Whether it said that it would, with <c>shutdown</c>.</returns>
    public static bool Run(
        Stream input,
        Stream output,
        IReadOnlyList<ILanguageRequest>? requests = null
    )
    {
        var client = new MessageWriter(output);
        var log = new ClientLog(client);
        var store = new FileSystemProjectStore(log);
        var buffered = new BufferedStream(input, InputBufferSize);
        requests ??= Requests();
        using var diagnosing = new SessionDiagnosis(client, log, store, requests);

        var session = new LanguageServerSession(
            MessageQueue.Over(new MessageReader(buffered, log)),
            client,
            log,
            diagnosing.Synchronize,
            requests
        );

        var isGoodbye = session.Run();

        return isGoodbye;
    }

    // Each session has its own: a request may keep what it answered.
    private static IReadOnlyList<ILanguageRequest> Requests() =>
        [
            new SemanticTokensRequest(),
            new DefinitionRequest(),
            new HoverRequest(),
            new ReferencesRequest(),
            new DocumentHighlightRequest(),
            new DocumentSymbolRequest(),
            new CompletionRequest(),
        ];
}
