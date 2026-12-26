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
        path.TargetPaths.Count == 0
            ? nodes.Any(x => IsMember(x, path.Member))
            : nodes.Any(x =>
                x is { IsRef: true, Value: null }
                && x.Name == path.Member
                && path.TargetPaths.All(target => Selects(x.Children, target, from: 0))
            );

    // A part of the key of a target may itself be a reference, whose key a shape of it selects.
    private static bool Selects(
        EquatableArray<ShapeNode> nodes,
        IReadOnlyList<string> path,
        int from
    ) =>
        from == path.Count - 1
            ? nodes.Any(x => IsMember(x, path[from]))
            : nodes.Any(x =>
                x is { IsRef: true, Value: null }
                && x.Name == path[from]
                && Selects(x.Children, path, from + 1)
            );

    // What the shape computes under the name of a member is not that member.
    private static bool IsMember(ShapeNode node, string name) =>
        node is { IsRef: false, Value: null } && node.Name == name;

    private static string Written(ElementKeyPath path) =>
        path.TargetPaths.Count == 0
            ? path.Member
            : $"{path.Member}: {{ {string.Join(", ", path.TargetPaths.Select(x => Nested(x, from: 0)))} }}";

    private static string Nested(IReadOnlyList<string> path, int from) =>
        from == path.Count - 1 ? path[from] : $"{path[from]}: {{ {Nested(path, from + 1)} }}";
}
