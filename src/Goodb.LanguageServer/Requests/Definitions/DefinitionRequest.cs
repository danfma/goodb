using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;

namespace Goodb.LanguageServer.Requests.Definitions;

/// <summary><c>textDocument/definition</c>: where what a name names is declared.</summary>
internal sealed class DefinitionRequest : ILanguageRequest
{
    public string Method => "textDocument/definition";

    public void Announce(Utf8JsonWriter capabilities) =>
        capabilities.WriteBoolean("definitionProvider"u8, true);

    public IDocumentQuestion Read(
        DocumentUri document,
        JsonValue parameters,
        PositionEncoding encoding
    ) =>
        new Question(document, RequestedPosition.Read(parameters.Property("position"u8)), encoding);

    private sealed class Question(
        DocumentUri document,
        TextPosition position,
        PositionEncoding encoding
    ) : IDocumentQuestion
    {
        public DocumentUri Document => document;

        public Action<Utf8JsonWriter> Answer(AnalyzedSource source)
        {
            var declaration = source.NameAt(position, encoding)?.Declaration;

            if (
                declaration is null
                || !source.Files.TryGetValue(declaration.FilePath, out var file)
            )
            {
                return json => json.WriteNullValue();
            }

            var span = declaration.TextSpan;
            var range = file.Text.RangeOf(span.Start, span.Length, encoding);
            var uri = (string)file.Uri;

            return json =>
            {
                json.WriteStartObject();
                json.WriteString("uri"u8, uri);
                WrittenRange.Write(json, "range"u8, range);
                json.WriteEndObject();
            };
        }
    }
}
