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

        var path = HasFileScheme(value) ? PathOf(value[FileScheme.Length..]) : value;

        return new DocumentUri(value, path);
    }

    /// <summary>The URI of a file that the client has not named.</summary>
    public static DocumentUri OfFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var separator = System.IO.Path.DirectorySeparatorChar;
        var parts = path.Split(separator).Select(Uri.EscapeDataString);
        var joined = string.Join('/', parts).TrimStart('/');

        // Two separators start a path on a share, whose server is the authority of the URI.
        var isShared = path.StartsWith(new string(separator, 2), StringComparison.Ordinal);

        return new DocumentUri(FileScheme + (isShared ? joined : "/" + joined), path);
    }

    public static implicit operator string(DocumentUri self) => self.Value;

    private static bool HasFileScheme(string value) =>
        value.StartsWith(FileScheme, StringComparison.OrdinalIgnoreCase);

    // What follows the scheme: the authority, which is empty or "localhost" for this machine, and the path.
    private static string PathOf(string named)
    {
        var slash = named.IndexOf('/', StringComparison.Ordinal);
        var authority = Uri.UnescapeDataString(slash < 0 ? named : named[..slash]);
        var path = slash < 0 ? string.Empty : Uri.UnescapeDataString(named[slash..]);

        // "file://c:/folder" is not what the scheme says, and names a drive all the same.
        if (authority is [_, ':'])
        {
            return LocalPath(authority + path);
        }

        var isHere =
            authority.Length == 0
            || authority.Equals("localhost", StringComparison.OrdinalIgnoreCase);

        return LocalPath(isHere ? path : "//" + authority + path);
    }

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
