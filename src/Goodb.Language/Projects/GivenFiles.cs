using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Goodb.SourceGeneration.Projects;

/// <summary>
/// The files that the compiler gave, each read once: a path that is listed more than once, and the second path of a file
/// of the project. The generator reads no disk, so it takes two files for one only when they have one text and their
/// paths say so: a second declaration of the same things is what they would be otherwise.
/// </summary>
internal static class GivenFiles
{
    public static ImmutableArray<T> ReadOnce<T>(
        IEnumerable<T> files,
        ProjectSettings settings,
        Func<T, string> pathOf,
        Func<T, string> textOf
    )
    {
        // Only a broken build gives one path two contents, and the first of them is read.
        var onePerPath = files
            .GroupBy(pathOf, StringComparer.Ordinal)
            .Select(x => x.First())
            .ToList();

        var inProject = onePerPath
            .Where(x => settings.IsInProject(pathOf(x)))
            .ToLookup(textOf, StringComparer.Ordinal);

        return
        [
            .. onePerPath.Where(x =>
                settings.IsInProject(pathOf(x))
                || !inProject[textOf(x)]
                    .Any(y => IsSecondPath(pathOf(x), settings.PathInProject(pathOf(y)), settings))
            ),
        ];
    }

    // It ends as the file of the project does from the project folder on, and no Link puts it elsewhere. A project
    // opened through a symbolic link has two such paths for a file that it lists by its real one.
    private static bool IsSecondPath(string path, string pathInProject, ProjectSettings settings)
    {
        var whole = path.Replace('\\', '/');
        var link = settings.LinkOf(path)?.Replace('\\', '/');

        // The .NET SDK gives a Link with the name alone to what is listed from outside, which says nothing.
        return whole.EndsWith("/" + pathInProject, StringComparison.Ordinal)
            && (link is null || link == pathInProject || link == whole.Split('/').Last());
    }
}
