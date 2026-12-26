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
        var start = folder.TrimEnd(separator) + separator;

        return path == folder || path.StartsWith(start, StringComparison.Ordinal);
    }
}
