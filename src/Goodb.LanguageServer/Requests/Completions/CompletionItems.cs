using System.Globalization;
using System.Text.Json;
using Goodb.LanguageServer.Documents;
using Goodb.SourceGeneration.Completions;

namespace Goodb.LanguageServer.Requests.Completions;

/// <summary>The items of a completion as the protocol writes them.</summary>
internal static class CompletionItems
{
    private const int SnippetFormat = 2;

    /// <param name="json">Where the list is written.</param>
    /// <param name="list">The items, in the order that they are to be shown in.</param>
    /// <param name="range">The word that an item replaces, as the client counts it.</param>
    /// <param name="takesSnippets">Whether the client takes snippets.</param>
    public static void Write(
        Utf8JsonWriter json,
        CompletionList list,
        TextRange range,
        bool takesSnippets
    )
    {
        json.WriteStartObject();
        json.WriteBoolean("isIncomplete"u8, false);
        json.WriteStartArray("items"u8);

        foreach (var (index, item) in list.Items.Index())
        {
            WriteItem(json, item, index, range, takesSnippets);
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private static void WriteItem(
        Utf8JsonWriter json,
        Completion item,
        int index,
        TextRange range,
        bool takesSnippets
    )
    {
        var snippet = takesSnippets ? item.Snippet : null;

        json.WriteStartObject();
        json.WriteString("label"u8, item.Label);
        json.WriteNumber("kind"u8, KindOf(item.Kind));

        if (item.Detail is { } detail)
        {
            json.WriteString("detail"u8, detail);
        }

        if (item.Documentation is { } documentation)
        {
            json.WriteString("documentation"u8, documentation);
        }

        // The items are in their order already, and the client would sort them by their labels.
        json.WriteString("sortText"u8, index.ToString("D5", CultureInfo.InvariantCulture));
        json.WriteString("filterText"u8, item.Label);

        if (snippet is not null)
        {
            json.WriteNumber("insertTextFormat"u8, SnippetFormat);
        }

        json.WriteStartObject("textEdit"u8);
        WrittenRange.Write(json, "range"u8, range);
        json.WriteString("newText"u8, snippet ?? item.Text);
        json.WriteEndObject();
        json.WriteEndObject();
    }

    // The numbers of CompletionItemKind.
    private static int KindOf(CompletionKind kind) =>
        kind switch
        {
            CompletionKind.Method => 2,
            CompletionKind.Function => 3,
            CompletionKind.Member => 5,
            CompletionKind.Row => 6,
            CompletionKind.Let => 6,
            CompletionKind.Lambda => 6,
            CompletionKind.Parameter => 6,
            CompletionKind.Binding => 6,
            CompletionKind.SessionValue => 6,
            CompletionKind.Entity => 7,
            CompletionKind.Collection => 7,
            CompletionKind.Trait => 8,
            CompletionKind.Annotation => 10,
            CompletionKind.Option => 10,
            CompletionKind.Property => 10,
            CompletionKind.Keyword => 14,
            CompletionKind.Body => 15,
            CompletionKind.Reference => 18,
            CompletionKind.ValueType => 22,
            CompletionKind.Scalar => 22,
            CompletionKind.Record => 22,
            CompletionKind.Alias => 22,
            _ => throw new NotSupportedException($"Unknown kind of item: {kind}"),
        };
}
