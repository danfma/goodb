namespace Goodb.LanguageServer.Documents;

/// <summary>The number the client gives a state of a document, repeated with what is said of that state.</summary>
/// <remarks>Every integer is one: the protocol asks only that it grows, which the server does not rely on.</remarks>
internal readonly record struct DocumentVersion
{
    private DocumentVersion(int value) => Value = value;

    public int Value { get; }

    public static DocumentVersion From(int value) => new(value);

    public static implicit operator int(DocumentVersion self) => self.Value;
}
