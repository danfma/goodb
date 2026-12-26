using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Sessions;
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

    public IDocumentQuestion Read(JsonValue parameters, ClientAgreement agreement) =>
        new Question(this, DocumentParameters.ReadIdentifier(parameters), agreement.Encoding);

    public void Follow(WorkspaceSnapshot snapshot, ClientAgreement agreement, MessageWriter client)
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
                var now = SemanticTokenData.Of(source, agreement.Encoding);
                isStale |= !now.AsSpan().SequenceEqual(answered.Data);
            }
        }

        if (!isStale)
        {
            return;
        }

        // It asks for every document again.
        _answered.Clear();

        if (agreement.RefreshesTokens)
        {
            client.Request(
                $"goodb/tokens/{++_refreshes}",
                "workspace/semanticTokens/refresh",
                parameters => parameters.WriteNullValue()
            );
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

    private sealed record Answered(Document Document, int[] Data);

    private sealed class Question(
        SemanticTokensRequest request,
        DocumentUri document,
        PositionEncoding encoding
    ) : IDocumentQuestion
    {
        public DocumentUri Document => document;

        public Action<Utf8JsonWriter> Answer(AnalyzedSource source)
        {
            var data = SemanticTokenData.Of(source, encoding);
            request._answered[document] = new Answered(source.Document, data);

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
