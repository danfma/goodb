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
        // A relative path says by itself where the file is in the project.
        var whole = Folders(filePath);
        var isRelative = !IsRooted(filePath);
        var hasProject = !string.IsNullOrEmpty(projectDir);

        if (isRelative && !hasProject)
        {
            return whole;
        }

        if (Resolved(whole) is { } folders)
        {
            if (isRelative)
            {
                return folders;
            }

            // Folder by folder, so that '/a/App' does not hold '/a/AppShared'.
            var project = hasProject ? Resolved(Segments(projectDir!)) : null;

            if (
                project is not null
                && folders.Take(project.Count).SequenceEqual(project, StringComparer.Ordinal)
            )
            {
                return [.. folders.Skip(project.Count)];
            }
        }

        return link is { Length: > 0 } && !IsRooted(link) ? Resolved(Folders(link)) ?? [] : [];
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
