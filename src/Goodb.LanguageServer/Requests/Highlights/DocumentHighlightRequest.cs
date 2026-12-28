using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;
using Goodb.SourceGeneration.Names;

namespace Goodb.LanguageServer.Requests.Highlights;

/// <summary>
/// <c>textDocument/documentHighlight</c>: the references of the document itself, with what each does with what it names.
/// </summary>
internal sealed class DocumentHighlightRequest : ILanguageRequest
{
    public string Method => "textDocument/documentHighlight";

    public void Announce(Utf8JsonWriter capabilities) =>
        capabilities.WriteBoolean("documentHighlightProvider"u8, true);

    public IDocumentQuestion Read(
        DocumentUri document,
        JsonValue parameters,
        PositionEncoding encoding
    ) =>
        new Question(document, RequestedPosition.Read(parameters.Property("position"u8)), encoding);

    // As the protocol numbers them.
    private static int KindOf(NameAccess access) =>
        access switch
        {
            NameAccess.Text => 1,
            NameAccess.Read => 2,
            NameAccess.Write => 3,
            _ => throw new NotSupportedException($"Unknown access of a name: {access}"),
        };

    private sealed class Question(
        DocumentUri document,
        TextPosition position,
        PositionEncoding encoding
    ) : IDocumentQuestion
    {
        public DocumentUri Document => document;

        public Action<Utf8JsonWriter> Answer(AnalyzedSource source)
        {
            var found = source.NameAt(position, encoding) is { } name
                ? NameReferences
                    .Find(source.Names, [source.Path], name, withDeclarations: true)
                    .Select(x =>
                        (
                            Range: source.Document.Text.RangeOf(
                                x.Location.TextSpan.Start,
                                x.Location.TextSpan.Length,
                                encoding
                            ),
                            Kind: KindOf(NameAccesses.Of(x, source.Names))
                        )
                    )
                    .ToList()
                : [];

            return json =>
            {
                json.WriteStartArray();

                foreach (var (range, kind) in found)
                {
                    json.WriteStartObject();
                    WrittenRange.Write(json, "range"u8, range);
                    json.WriteNumber("kind"u8, kind);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
            };
        }
    }
}
