using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The members of its key that the shape of a <c>Set</c> has to select (034).</summary>
internal static class SetShapeRules
{
    /// <summary>
    /// Those that <paramref name="nodes"/> leave out, as they would be written in the shape. A reference of the key is
    /// selected by a shape of it that has the key of its target.
    /// </summary>
    public static IReadOnlyList<string> LeftOut(
        ReferenceModel set,
        CatalogEntity element,
        EquatableArray<ShapeNode> nodes,
        EntityCatalog entities
    ) =>
        [
            .. ElementKey
                .Of(set, element.Model)
                .Select(name => Missing(name, element, nodes, entities))
                .OfType<string>(),
        ];

    private static string? Missing(
        string name,
        CatalogEntity element,
        EquatableArray<ShapeNode> nodes,
        EntityCatalog entities
    )
    {
        var reference = element.Model.References.FirstOrDefault(x => x.Name == name);

        if (reference is null)
        {
            return nodes.Any(x => !x.IsRef && x.Name == name) ? null : name;
        }

        var id = EntityColumns.SingleKey(entities.Target(element, reference)!.Model)!.Name;

        var isSelected = nodes.Any(x =>
            x.IsRef && x.Name == name && x.Children.Any(c => !c.IsRef && c.Name == id)
        );

        return isSelected ? null : $"{name}: {{ {id} }}";
    }
}
