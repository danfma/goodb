namespace Goodb.LanguageServer.Documents;

/// <summary>One state of a document. An edit, or a change on the disk, makes another.</summary>
internal sealed class Document
{
    private Document(DocumentUri uri, DocumentVersion? version, DocumentText text)
    {
        Uri = uri;
        Version = version;
        Text = text;
    }

    public DocumentUri Uri { get; }

    /// <summary>The version of a document that the client has open; a file that it does not have open has none.</summary>
    public DocumentVersion? Version { get; }

    public DocumentText Text { get; }

    public bool IsOpen => Version is not null;

    /// <summary>The document in its next version: each change is over the text that the one before it left.</summary>
    public Document With(
        DocumentVersion version,
        IEnumerable<ContentChange> changes,
        PositionEncoding encoding
    )
    {
        var text = changes.Aggregate(Text, (text, change) => text.With(change, encoding));

        return Open(Uri, version, text);
    }

    public static Document Open(DocumentUri uri, DocumentVersion version, DocumentText text) =>
        new(uri, version, text);

    public static Document OnDisk(string path, string content) =>
        new(DocumentUri.OfFile(path), version: null, new DocumentText(content));
}
