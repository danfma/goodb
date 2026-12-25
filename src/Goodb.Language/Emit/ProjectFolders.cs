using System;
using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The folders that a file has in its project, which its namespace is made of. A file from outside of the project
/// folder has those its <c>Link</c> says, and never those of the machine.
/// </summary>
internal static class ProjectFolders
{
    public static IReadOnlyList<string> Of(string? projectDir, string filePath, string? link)
    {
        if (Inside(projectDir, filePath) is { } folders)
        {
            return folders;
        }

        return link is { Length: > 0 } && !IsRooted(link) ? Resolved(Folders(link)) ?? [] : [];
    }

    /// <summary>The folders of a file below the folder of the project; null when it is not below it.</summary>
    public static IReadOnlyList<string>? Inside(string? projectDir, string filePath)
    {
        // A relative path says by itself where the file is in the project.
        var whole = Folders(filePath);
        var isRelative = !IsRooted(filePath);
        var hasProject = !string.IsNullOrEmpty(projectDir);

        if (isRelative && !hasProject)
        {
            return whole;
        }

        var resolved = Resolved(whole);

        if (isRelative)
        {
            return resolved;
        }

        if (resolved is null || !hasProject)
        {
            return null;
        }

        // Folder by folder, so that '/a/App' does not hold '/a/AppShared'.
        var project = Resolved(Segments(projectDir!));

        return
            project is not null
            && resolved.Take(project.Count).SequenceEqual(project, StringComparer.Ordinal)
            ? [.. resolved.Skip(project.Count)]
            : null;
    }

    // What precedes the file name, split by either separator.
    private static IReadOnlyList<string> Folders(string filePath)
    {
        var segments = filePath.Split('/', '\\');

        return [.. segments.Take(segments.Length - 1).Where(x => x.Length > 0)];
    }

    private static IReadOnlyList<string> Segments(string directory) =>
        [.. directory.Split('/', '\\').Where(x => x.Length > 0)];

    // Without '.' and '..'; null when '..' leaves the folder the path starts in.
    private static List<string>? Resolved(IReadOnlyList<string> segments)
    {
        var resolved = new List<string>();

        foreach (var segment in segments.Where(x => x != "."))
        {
            if (segment != "..")
            {
                resolved.Add(segment);
            }
            else if (resolved.Count == 0)
            {
                return null;
            }
            else
            {
                resolved.RemoveAt(resolved.Count - 1);
            }
        }

        return resolved;
    }

    private static bool IsRooted(string path) =>
        path.Length > 0 && (path[0] is '/' or '\\' || (path.Length > 1 && path[1] == ':'));
}
