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
            ? nodes.Any(x => IsMember(x, path.Member))
            : nodes.Any(x =>
                x.IsRef && x.Name == path.Member && x.Children.Any(c => IsMember(c, path.TargetId))
            );

    // What the shape computes under the name of a member is not that member.
    private static bool IsMember(ShapeNode node, string name) =>
        node is { IsRef: false, Value: null } && node.Name == name;

    private static string Written(ElementKeyPath path) =>
        path.TargetId is null ? path.Member : $"{path.Member}: {{ {path.TargetId} }}";
}
