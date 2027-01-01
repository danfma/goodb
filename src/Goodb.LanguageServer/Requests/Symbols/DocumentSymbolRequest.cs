using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;
using Goodb.SourceGeneration.Documentation;
using Goodb.SourceGeneration.Names;

namespace Goodb.LanguageServer.Requests.Symbols;

/// <summary><c>textDocument/documentSymbol</c>: what the document declares, each with what it holds.</summary>
internal sealed class DocumentSymbolRequest : ILanguageRequest
{
    public string Method => "textDocument/documentSymbol";

    public void Announce(Utf8JsonWriter capabilities) =>
        capabilities.WriteBoolean("documentSymbolProvider"u8, true);

    public IDocumentQuestion Read(
        DocumentUri document,
        JsonValue parameters,
        PositionEncoding encoding
    ) => new Question(document, encoding);

    // As the protocol numbers them.
    private static int KindOf(NameKind kind) =>
        kind switch
        {
            NameKind.Module => 2,
            NameKind.Group or NameKind.Rules => 3,
            NameKind.Entity => 5,
            NameKind.Query or NameKind.Mutation => 6,
            NameKind.Member or NameKind.ComputedMember => 8,
            NameKind.Trait => 11,
            NameKind.DatabaseFunction or NameKind.WrittenFunction => 12,
            NameKind.Scalar or NameKind.Record => 23,
            NameKind.Alias => 26,
            _ => throw new NotSupportedException($"Unknown kind of symbol: {kind}"),
        };

    private sealed class Question(DocumentUri document, PositionEncoding encoding)
        : IDocumentQuestion
    {
        public DocumentUri Document => document;

        public Action<Utf8JsonWriter> Answer(AnalyzedSource source)
        {
            var text = source.Document.Text;
            var symbols = DocumentOutline.Of(source.Path, text.Content, source.Naming);

            return json => Write(json, symbols, text);
        }

        private void Write(
            Utf8JsonWriter json,
            IReadOnlyList<OutlineSymbol> symbols,
            DocumentText text
        )
        {
            json.WriteStartArray();

            foreach (var symbol in symbols)
            {
                var range = symbol.Range;
                var selection = symbol.Selection;

                json.WriteStartObject();
                json.WriteString("name"u8, symbol.Name);
                json.WriteNumber("kind"u8, KindOf(symbol.Kind));

                WrittenRange.Write(
                    json,
                    "range"u8,
                    text.RangeOf(range.Start, range.Length, encoding)
                );

                WrittenRange.Write(
                    json,
                    "selectionRange"u8,
                    text.RangeOf(selection.Start, selection.Length, encoding)
                );

                json.WritePropertyName("children"u8);
                Write(json, symbol.Children, text);
                json.WriteEndObject();
            }

            json.WriteEndArray();
        }
    }
}
