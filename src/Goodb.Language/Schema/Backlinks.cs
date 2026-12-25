using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Finds what connects the elements of a collection to its owner.</summary>
internal static class Backlinks
{
    /// <summary>
    /// The references of <paramref name="element"/> that point to <paramref name="owner"/> and can hold the elements of
    /// <paramref name="collection"/>: the one its <c>owner:</c> names, or else any.
    /// </summary>
    public static IReadOnlyList<ReferenceModel> Of(
        EntityModel element,
        EntityModel owner,
        ReferenceModel collection
    ) =>
        [
            .. All(element, owner)
                .Where(x => collection.Owner is not { } named || named.Member == x.Name),
        ];

    /// <summary>Every reference of <paramref name="element"/> that points to <paramref name="owner"/>.</summary>
    public static IEnumerable<ReferenceModel> All(EntityModel element, EntityModel owner) =>
        element.References.Where(x => x.Kind == ReferenceKind.Ref && x.TargetEntity == owner.Name);
}
