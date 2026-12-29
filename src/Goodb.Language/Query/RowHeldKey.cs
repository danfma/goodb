using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The key of a referred entity, or what of it is under a path, as the row that refers holds it: a shape that names
/// members of the key alone is read from that row, and joins nothing.
/// </summary>
/// <param name="Row">The entity of the row that refers.</param>
/// <param name="Columns">Its columns of the reference, each with its path from the entity that the shape is of.</param>
internal sealed record RowHeldKey(CatalogEntity Row, IReadOnlyList<ReferenceColumn> Columns)
{
    /// <summary>
    /// The columns that say whether an optional reference is there, which a required shared column does not. Empty for a
    /// required reference.
    /// </summary>
    public IReadOnlyList<ReferenceColumn> Guards { get; init; } = [];

    /// <summary>The column that holds a member of the key.</summary>
    public ReferenceColumn Of(PropertyModel member) => Columns.First(x => IsOf(x, member.Name));

    /// <summary>What is held of the key that the reference of that name, a part of this one, points at.</summary>
    public RowHeldKey Under(string reference) =>
        this with
        {
            Columns =
            [
                .. Columns
                    .Where(x => x.Path.Count > 1 && x.Path[0] == reference)
                    .Select(x => x with { Path = new EquatableArray<string>([.. x.Path.Skip(1)]) }),
            ],
        };

    /// <summary>
    /// Whether every member that the nodes of a shape of <paramref name="entity"/> read is held. A collection, and any
    /// other member of the entity, is read through its row, which is joined then.
    /// </summary>
    public bool Holds(
        EquatableArray<ShapeNode> nodes,
        CatalogEntity entity,
        EntityCatalog entities
    ) =>
        nodes.All(node =>
            node switch
            {
                // What a shape computes is read where its names say, and joins what it needs itself.
                { Value: { }, IsRef: false } => true,
                { IsRef: true } => HoldsReference(node, entity, entities),
                _ => Columns.Any(x => IsOf(x, node.Name)),
            }
        );

    private bool HoldsReference(ShapeNode node, CatalogEntity entity, EntityCatalog entities)
    {
        var reference = entity.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == node.Name
        );

        if (reference is null || entities.Target(entity, reference) is not { } target)
        {
            return false;
        }

        var under = Under(node.Name);

        // Without a column of its own, nothing says whether an optional reference is there.
        return under.Columns.Count > 0
            && (reference.IsRequired || under.Columns.Own().Count > 0)
            && under.Holds(node.Children, target, entities);
    }

    private static bool IsOf(ReferenceColumn column, string member) =>
        column.Path.Count == 1 && column.Path[0] == member;
}
