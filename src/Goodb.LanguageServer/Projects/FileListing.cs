namespace Goodb.LanguageServer.Projects;

/// <summary>What a search of the folder of a project found.</summary>
/// <param name="Files">The paths of the files that the build takes, in ordinal order.</param>
/// <param name="Unlisted">The folders that are there and could not be listed: what they hold is not known.</param>
internal sealed record FileListing(IReadOnlyList<string> Files, IReadOnlyList<string> Unlisted)
{
    /// <summary>Whether a file may be there all the same, though it is not among those that were found.</summary>
    public bool MayHold(string path) =>
        Unlisted.Any(x =>
            path.StartsWith(
                x.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.Ordinal
            )
        );
}
