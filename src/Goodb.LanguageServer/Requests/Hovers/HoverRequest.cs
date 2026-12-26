using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;
using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Names;

namespace Goodb.LanguageServer.Requests.Hovers;

/// <summary><c>textDocument/hover</c>: what there is to show of the name at a place.</summary>
internal sealed class HoverRequest : ILanguageRequest
{
    private const string Markdown = "markdown";

    // Set before the thread that answers starts.
    private bool _takesMarkdown;

    public string Method => "textDocument/hover";

    public void Announce(Utf8JsonWriter capabilities) =>
        capabilities.WriteBoolean("hoverProvider"u8, true);

    public void Agree(JsonValue initialization)
    {
        var formats = initialization
            .Property("capabilities"u8)
            .Property("textDocument"u8)
            .Property("hover"u8)
            .Property("contentFormat"u8);

        if (!formats.IsArray)
        {
            return;
        }

        foreach (var format in formats)
        {
            _takesMarkdown |= format.IsText && format.Text() == Markdown;
        }
    }

    public IDocumentQuestion Read(
        DocumentUri document,
        JsonValue parameters,
        PositionEncoding encoding
    ) =>
        new Question(
            document,
            RequestedPosition.Read(parameters.Property("position"u8)),
            encoding,
            _takesMarkdown
        );

    private sealed class Question(
        DocumentUri document,
        TextPosition position,
        PositionEncoding encoding,
        bool isMarkdown
    ) : IDocumentQuestion
    {
        public DocumentUri Document => document;

        public Action<Utf8JsonWriter> Answer(AnalyzedSource source)
        {
            if (
                source.Project is not { } project
                || source.NameAt(position, encoding) is not { } name
                || Hovering.Of(project, source.Names, name, source.TextOf, source.Naming)
                    is not { } hover
            )
            {
                return json => json.WriteNullValue();
            }

            var span = name.Location.TextSpan;
            var range = source.Document.Text.RangeOf(span.Start, span.Length, encoding);
            var value = isMarkdown ? HoverText.Markdown(hover) : HoverText.Plain(hover);

            return json =>
            {
                json.WriteStartObject();
                json.WriteStartObject("contents"u8);
                json.WriteString("kind"u8, isMarkdown ? Markdown : "plaintext");
                json.WriteString("value"u8, value);
                json.WriteEndObject();
                WrittenRange.Write(json, "range"u8, range);
                json.WriteEndObject();
            };
        }
    }
}
