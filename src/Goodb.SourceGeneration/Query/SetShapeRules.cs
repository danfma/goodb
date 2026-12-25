using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>The members of its key that the shape of a <c>Set</c> has to select (034).</summary>
internal static class SetShapeRules
{
    /// <summary>
    /// Those of <paramref name="key"/> that <paramref name="nodes"/> leave out, as they would be written in the shape. A
    /// reference of the key is selected by a shape of it that has the key of its target.
    /// </summary>
    public static IReadOnlyList<string> LeftOut(
        IReadOnlyList<ElementKeyPath> key,
        EquatableArray<ShapeNode> nodes
    ) => [.. key.Where(x => !IsSelected(x, nodes)).Select(Written)];

    private static bool IsSelected(ElementKeyPath path, EquatableArray<ShapeNode> nodes) =>
        path.TargetId is null
            ? nodes.Any(x => !x.IsRef && x.Name == path.Member)
            : nodes.Any(x =>
                x.IsRef
                && x.Name == path.Member
                && x.Children.Any(c => !c.IsRef && c.Name == path.TargetId)
            );

    private static string Written(ElementKeyPath path) =>
        path.TargetId is null ? path.Member : $"{path.Member}: {{ {path.TargetId} }}";
}
