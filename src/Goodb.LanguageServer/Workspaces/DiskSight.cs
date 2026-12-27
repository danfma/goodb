using Goodb.LanguageServer.Projects;

namespace Goodb.LanguageServer.Workspaces;

/// <summary>What of the disk the client tells of: what it has open, and what it can be asked for besides.</summary>
/// <param name="area">The folders that the client has open.</param>
/// <param name="outside">Asks for other folders; <see langword="null"/> when the client takes no such request.</param>
internal sealed class DiskSight(WatchedArea area, IOutsideWatch? outside)
{
    private readonly HashSet<string> _askedProjects = [];
    private readonly HashSet<string> _askedSharedFolders = [];

    /// <summary>A client that tells of all there is.</summary>
    public static DiskSight OfEverything() => new(WatchedArea.Everything, outside: null);

    /// <summary>
    /// Asks the client, once, for the files of a project that are not among what it has open, when it can be asked.
    /// </summary>
    /// <returns>Whether the changes of all of them are told of.</returns>
    public bool EnsureWatched(ProjectBuild project)
    {
        var isProjectSeen = IsSeen(project.Folder, _askedProjects, x => outside!.WatchProject(x));

        var arePropertiesSeen = IsSharedSeen(project.SharedPropertiesFile);
        var areTargetsSeen = IsSharedSeen(project.SharedTargetsFile);

        return isProjectSeen && arePropertiesSeen && areTargetsSeen;
    }

    private bool IsSharedSeen(string? file) =>
        file is null
        || IsSeen(
            Path.GetDirectoryName(file)!,
            _askedSharedFolders,
            x => outside!.WatchSharedFiles(x)
        );

    private bool IsSeen(string folder, HashSet<string> asked, Action<string> ask)
    {
        if (area.Reaches(folder))
        {
            return true;
        }

        if (outside is null)
        {
            return false;
        }

        if (asked.Add(folder))
        {
            ask(folder);
        }

        return true;
    }
}
