namespace Goodb.LanguageServer.Workspaces;

/// <summary>The folders that the client has open, whose changes on the disk it tells of.</summary>
/// <param name="Folders">Their paths.</param>
internal sealed record WatchedArea(IReadOnlyList<string> Folders)
{
    /// <summary>All of the disk.</summary>
    public static WatchedArea Everything { get; } = new([Path.DirectorySeparatorChar.ToString()]);

    public bool Reaches(string path) => Folders.Any(x => IsWithin(path, x));

    private static bool IsWithin(string path, string folder)
    {
        var separator = Path.DirectorySeparatorChar;

        return Ended(path).StartsWith(Ended(folder), StringComparison.Ordinal);

        // A client may write a folder with its last separator or without it.
        string Ended(string written) => written.TrimEnd(separator) + separator;
    }
}
