using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Names;

/// <summary>
/// Where each thing is named, over the files of a project (039).
/// </summary>
internal static class NameReferences
{
    /// <summary>
    /// Finds the references of <paramref name="name"/> across <paramref name="paths"/> in the order of the files and of
    /// their places; none for a name that no file declares.
    /// </summary>
    public static IReadOnlyList<Name> Find(
        NameIndex index,
        IEnumerable<string> paths,
        Name name,
        bool withDeclarations
    )
    {
        if (
            name.Declaration is null
            || name.Kind
                is NameKind.AtomicBlock
                    or NameKind.JsonCast
                    or NameKind.InZone
                    or NameKind.ValueCast
        )
        {
            return [];
        }

        var meaning = MeaningOf(index, name);

        return
        [
            .. paths
                .OrderBy(x => x, System.StringComparer.Ordinal)
                // One word may name two things, and both is what a reference to itself shares.
                .SelectMany(path =>
                    index
                        .Of(path)
                        .Concat(index.SecondOf(path))
                        .Where(x =>
                            (withDeclarations || x.Location != x.Declaration)
                            && MeaningOf(index, x) == meaning
                        )
                        .OrderBy(x => x.Location.TextSpan.Start)
                        .GroupBy(x => x.Location, (_, names) => names.First())
                ),
        ];
    }

    // Every file of a module declares it, so it is known by its name and not by one declaration.
    private static (LocationInfo? Declaration, string? Module) MeaningOf(
        NameIndex index,
        Name name
    ) => name.Kind == NameKind.Module ? (null, index.Written(name)) : (name.Declaration, null);
}
