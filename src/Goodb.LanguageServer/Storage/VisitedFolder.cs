namespace Goodb.LanguageServer.Storage;

/// <summary>A folder that the search of a project came to, and the way there.</summary>
/// <param name="Path">The path by which it was found, which is the one that the build gives to the generator.</param>
/// <param name="RealPath">Where it is, when its path goes through symbolic links.</param>
/// <param name="Parent">The folder that holds it; none for that of the project.</param>
internal sealed record VisitedFolder(string Path, string RealPath, VisitedFolder? Parent)
{
    // One link after the other. macOS follows as many.
    private const int MostLinks = 32;

    public bool IsTopmost => Parent is null;

    /// <summary>The folder in this one, wherever a link leads; <see langword="null"/> when it leads back up, without end.</summary>
    public VisitedFolder? Child(DirectoryInfo folder)
    {
        // A relative link starts from where it is, not from the path by which it was found.
        var place = System.IO.Path.Combine(RealPath, folder.Name);

        if (!folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return new VisitedFolder(folder.FullName, place, this);
        }

        var target = RealPathOf(place);

        return IsWithin(target) ? null : new VisitedFolder(folder.FullName, target, this);
    }

    private bool IsWithin(string target)
    {
        var start = WithSeparator(target);

        for (var next = this; next is not null; next = next.Parent)
        {
            if (WithSeparator(next.RealPath).StartsWith(start, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static VisitedFolder Of(string projectPath) =>
        new(projectPath, RealPathOf(projectPath), Parent: null);

    // A link may stand anywhere in the path, and lead to a path with others.
    private static string RealPathOf(string path, int linksLeft = MostLinks)
    {
        if (System.IO.Path.GetDirectoryName(path) is not { } parent)
        {
            return path;
        }

        var place = System.IO.Path.Combine(
            RealPathOf(parent, linksLeft),
            System.IO.Path.GetFileName(path)
        );

        if (new DirectoryInfo(place).ResolveLinkTarget(returnFinalTarget: true) is not { } target)
        {
            return place;
        }

        return linksLeft > 0
            ? RealPathOf(target.FullName, linksLeft - 1)
            : throw new IOException($"{path} goes through too many links");
    }

    private static string WithSeparator(string path) =>
        System.IO.Path.EndsInDirectorySeparator(path)
            ? path
            : path + System.IO.Path.DirectorySeparatorChar;
}
