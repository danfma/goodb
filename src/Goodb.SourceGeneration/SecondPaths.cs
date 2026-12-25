using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Goodb.SourceGeneration;

/// <summary>
/// Leaves out the second path of a file that the compiler was given twice. The generator reads no disk, so it takes two
/// files for one only when they have one text and their paths say so: a second declaration of the same things is what
/// they would be otherwise.
/// </summary>
internal static class SecondPaths
{
    public static ImmutableArray<T> Without<T>(
        ImmutableArray<T> files,
        GeneratorConfig config,
        Func<T, string> pathOf,
        Func<T, string> textOf
    )
    {
        var inProject = files
            .Where(x => config.IsInProject(pathOf(x)))
            .ToLookup(textOf, StringComparer.Ordinal);

        return
        [
            .. files.Where(x =>
                config.IsInProject(pathOf(x))
                || !inProject[textOf(x)].Any(y => config.CanBeSecondPathOf(pathOf(x), pathOf(y)))
            ),
        ];
    }
}
