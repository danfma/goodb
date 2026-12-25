using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Where the record of an element of a <c>Set</c> holds one member of its key (034).</summary>
/// <param name="Member">The member of the element.</param>
/// <param name="TargetId">The key of the target, when the member is a reference.</param>
internal sealed record ElementKeyPath(string Member, string? TargetId)
{
    /// <summary>
    /// The members of the key of <paramref name="set"/>, or <see langword="null"/> when one is a reference to an entity
    /// without a single key, which is reported with the schema.
    /// </summary>
    public static IReadOnlyList<ElementKeyPath>? Of(
        ReferenceModel set,
        CatalogEntity element,
        EntityCatalog entities
    )
    {
        var paths = new List<ElementKeyPath>();

        foreach (var name in ElementKey.Of(set, element.Model))
        {
            var reference = element.Model.References.FirstOrDefault(x => x.Name == name);

            if (reference is null)
            {
                paths.Add(new ElementKeyPath(name, null));

                continue;
            }

            if (
                entities.Target(element, reference) is not { } target
                || EntityColumns.SingleKey(target.Model) is not { } id
            )
            {
                return null;
            }

            paths.Add(new ElementKeyPath(name, id.Name));
        }

        return paths;
    }
}
