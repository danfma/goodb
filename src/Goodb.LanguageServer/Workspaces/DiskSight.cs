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
    /// Whether the changes of the files of a project are told of. Those that are not among what the client has open are
    /// asked for here, when it can be asked.
    /// </summary>
    public bool Sees(ProjectBuild project)
    {
        var isProjectSeen = IsSeen(project.Folder, _askedProjects, x => outside!.WatchProject(x));

        var isSharedSeen =
            project.SharedFile is not { } shared
            || IsSeen(
                Path.GetDirectoryName(shared)!,
                _askedSharedFolders,
                x => outside!.WatchSharedFile(x)
            );

        return isProjectSeen && isSharedSeen;
    }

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
