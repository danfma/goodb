using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Requests.SemanticTokens;

/// <summary>
/// <c>textDocument/semanticTokens/full</c>: the color of each name from what it names. It keeps what it answered, to ask
/// the client to come again when another file changes it.
/// </summary>
internal sealed class SemanticTokensRequest : ILanguageRequest, ISnapshotFollower
{
    // Of the thread that answers alone.
    private readonly Dictionary<DocumentUri, Answered> _answered = [];

    // Set before the thread that answers starts.
    private bool _isRefreshOffered;

    // Of the thread that answers alone.
    private int _refreshes;

    public string Method => "textDocument/semanticTokens/full";

    public void Announce(Utf8JsonWriter capabilities)
    {
        capabilities.WriteStartObject("semanticTokensProvider"u8);
        capabilities.WriteStartObject("legend"u8);
        WriteNames(capabilities, "tokenTypes"u8, TokenLegend.Types);
        WriteNames(capabilities, "tokenModifiers"u8, TokenLegend.Modifiers);
        capabilities.WriteEndObject();
        capabilities.WriteBoolean("full"u8, true);
        capabilities.WriteEndObject();
    }

    public void Agree(JsonValue initialization) =>
        _isRefreshOffered = initialization
            .Property("capabilities"u8)
            .Property("workspace"u8)
            .Property("semanticTokens"u8)
            .Property("refreshSupport"u8)
            .IsTrue;

    public IDocumentQuestion Read(
        DocumentUri document,
        JsonValue parameters,
        PositionEncoding encoding
    ) => new Question(this, document, encoding);

    public void Follow(WorkspaceSnapshot snapshot, MessageWriter client)
    {
        var isStale = false;

        foreach (var (uri, answered) in _answered.ToList())
        {
            // The client asks again on its own for a document that it changed.
            if (snapshot.Find(uri) is not { } source || source.Document != answered.Document)
            {
                _answered.Remove(uri);
            }
            else
            {
                var now = EncodedTokens.Of(source, answered.Encoding);
                isStale |= !now.AsSpan().SequenceEqual(answered.Data);
            }
        }

        if (!isStale)
        {
            return;
        }

        // It asks for every document again.
        _answered.Clear();

        if (_isRefreshOffered)
        {
            client.Request($"goodb/tokens/{++_refreshes}", "workspace/semanticTokens/refresh");
        }
    }

    private static void WriteNames(Utf8JsonWriter json, ReadOnlySpan<byte> property, string[] names)
    {
        json.WriteStartArray(property);

        foreach (var name in names)
        {
            json.WriteStringValue(name);
        }

        json.WriteEndArray();
    }

    private sealed record Answered(Document Document, PositionEncoding Encoding, int[] Data);

    private sealed class Question(
        SemanticTokensRequest request,
        DocumentUri document,
        PositionEncoding encoding
    ) : IDocumentQuestion
    {
        public DocumentUri Document => document;

        public Action<Utf8JsonWriter> Answer(AnalyzedSource source)
        {
            var data = EncodedTokens.Of(source, encoding);
            request._answered[document] = new Answered(source.Document, encoding, data);

            return json =>
            {
                json.WriteStartObject();
                json.WriteStartArray("data"u8);

                foreach (var number in data)
                {
                    json.WriteNumberValue(number);
                }

                json.WriteEndArray();
                json.WriteEndObject();
            };
        }
    }
}
