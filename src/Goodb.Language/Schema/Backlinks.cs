using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Finds what connects the elements of a collection to its owner.</summary>
internal static class Backlinks
{
    /// <summary>The references of <paramref name="element"/> that point to <paramref name="owner"/>.</summary>
    public static IReadOnlyList<ReferenceModel> Of(EntityModel element, EntityModel owner) =>
        [
            .. element.References.Where(x =>
                x.Kind == ReferenceKind.Ref && x.TargetEntity == owner.Name
            ),
        ];
}
