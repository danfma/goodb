namespace Goodb.LanguageServer.Documents;

/// <summary>
/// How the client names a document. Two spellings that lead to one file, as <c>%20</c> and a space do, are equal.
/// </summary>
internal readonly record struct DocumentUri
{
    private const string FileScheme = "file://";

    private DocumentUri(string value, string path)
    {
        Value = value;
        Path = path;
    }

    /// <summary>The URI as it was spelled.</summary>
    public string Value { get; }

    /// <summary>The path of the file, or the URI itself when the document is not a file.</summary>
    public string Path { get; }

    public bool IsFile => HasFileScheme(Value);

    public bool Equals(DocumentUri other) =>
        string.Equals(Path, other.Path, StringComparison.Ordinal);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Path);

    public static DocumentUri From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        var path = HasFileScheme(value)
            ? LocalPath(Uri.UnescapeDataString(value[FileScheme.Length..]))
            : value;

        return new DocumentUri(value, path);
    }

    /// <summary>The URI of a file that the client has not named.</summary>
    public static DocumentUri OfFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var parts = path.Split(System.IO.Path.DirectorySeparatorChar).Select(Uri.EscapeDataString);

        return new DocumentUri(FileScheme + "/" + string.Join('/', parts).TrimStart('/'), path);
    }

    public static implicit operator string(DocumentUri self) => self.Value;

    private static bool HasFileScheme(string value) =>
        value.StartsWith(FileScheme, StringComparison.OrdinalIgnoreCase);

    // "/c:/folder" is a path of Windows, whose separator is another there. Elsewhere both separators are one.
    private static string LocalPath(string path)
    {
        var local = path.Length > 2 && path[0] == '/' && path[2] == ':' ? path[1..] : path;

        return local.Replace(
            System.IO.Path.AltDirectorySeparatorChar,
            System.IO.Path.DirectorySeparatorChar
        );
    }
}
