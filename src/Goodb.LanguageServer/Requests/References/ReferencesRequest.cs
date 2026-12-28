using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.LanguageServer.Protocol;
using Goodb.LanguageServer.Workspaces;
using Goodb.SourceGeneration.Names;

namespace Goodb.LanguageServer.Requests.References;

/// <summary><c>textDocument/references</c>: where what a name names is named, in every file of the project.</summary>
internal sealed class ReferencesRequest : ILanguageRequest
{
    public string Method => "textDocument/references";

    public void Announce(Utf8JsonWriter capabilities) =>
        capabilities.WriteBoolean("referencesProvider"u8, true);

    public IDocumentQuestion Read(
        DocumentUri document,
        JsonValue parameters,
        PositionEncoding encoding
    ) =>
        new Question(
            document,
            RequestedPosition.Read(parameters.Property("position"u8)),
            encoding,
            parameters.Property("context"u8).Property("includeDeclaration"u8).IsTrue
        );

    private sealed class Question(
        DocumentUri document,
        TextPosition position,
        PositionEncoding encoding,
        bool withDeclarations
    ) : IDocumentQuestion
    {
        public DocumentUri Document => document;

        public Action<Utf8JsonWriter> Answer(AnalyzedSource source)
        {
            var found = source.NameAt(position, encoding) is { } name
                ? NameReferences
                    .Find(source.Names, source.Files.Keys, name, withDeclarations)
                    .Select(x => LocationOf(source.Files[x.Location.FilePath], x))
                    .ToList()
                : [];

            return json =>
            {
                json.WriteStartArray();

                foreach (var (uri, range) in found)
                {
                    json.WriteStartObject();
                    json.WriteString("uri"u8, uri);
                    WrittenRange.Write(json, "range"u8, range);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
            };
        }

        private (string Uri, TextRange Range) LocationOf(Document file, Name name)
        {
            var span = name.Location.TextSpan;

            return ((string)file.Uri, file.Text.RangeOf(span.Start, span.Length, encoding));
        }
    }
}
