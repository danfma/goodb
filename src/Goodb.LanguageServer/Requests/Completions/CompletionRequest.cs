using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;
using Goodb.SourceGeneration.Completions;

namespace Goodb.LanguageServer.Requests.Completions;

/// <summary><c>textDocument/completion</c>: what may be written at a place.</summary>
internal sealed class CompletionRequest : ILanguageRequest
{
    // Set before the thread that answers starts.
    private bool _takesSnippets;

    // Of the one thread that answers.
    private readonly DeclarationComments _comments = new();

    public string Method => "textDocument/completion";

    public void Announce(Utf8JsonWriter capabilities)
    {
        capabilities.WriteStartObject("completionProvider"u8);
        capabilities.WriteStartArray("triggerCharacters"u8);
        capabilities.WriteStringValue("."u8);
        capabilities.WriteStringValue("@"u8);
        capabilities.WriteStringValue(":"u8);
        capabilities.WriteEndArray();
        capabilities.WriteEndObject();
    }

    public void Agree(JsonValue initialization)
    {
        var support = initialization
            .Property("capabilities"u8)
            .Property("textDocument"u8)
            .Property("completion"u8)
            .Property("completionItem"u8)
            .Property("snippetSupport"u8);

        _takesSnippets = support.IsTrue;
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
            _takesSnippets,
            _comments
        );

    private sealed class Question(
        DocumentUri document,
        TextPosition position,
        PositionEncoding encoding,
        bool takesSnippets,
        DeclarationComments comments
    ) : ITypedTextQuestion
    {
        public DocumentUri Document => document;

        public Action<Utf8JsonWriter> Answer(AnalyzedSource source)
        {
            var text = source.Document.Text;

            var question = new CompletionQuestion(
                source.Path,
                text.Content,
                source.Settings,
                source.Project,
                source.TextOf
            )
            {
                Comments = comments,
            };

            var list = GoodbCompletions.At(question, text.OffsetOf(position, encoding));
            var range = text.RangeOf(list.Word.Start, list.Word.Length, encoding);

            return json => CompletionItems.Write(json, list, range, takesSnippets);
        }
    }
}
