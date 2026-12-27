using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// A collection with a table is selected by its name alone (048), as a member that is one value. One of values is read
/// as the values of the rows of its table, and one of a <c>struct</c> as the record of each row.
/// </summary>
internal static class TableCollectionNodes
{
    public static ShapeNode Expanded(ShapeNode node, EntityModel entity)
    {
        if (node is not { IsRef: false, Value: null } || ItemsOf(node, entity) is not { } items)
        {
            return node;
        }

        return items.ItemRecord is { } record ? OfRecords(node, items, record) : OfValues(node);
    }

    /// <summary>Whether the node says more than the name of a collection of values.</summary>
    public static bool IsSelectedOtherwise(ShapeNode written, EntityModel entity) =>
        written is { IsRef: true, Value: null } && ItemsOf(written, entity) is { ItemRecord: null };

    private static ShapeNode OfValues(ShapeNode node) =>
        node with
        {
            IsRef = true,
            Member = new EquatableArray<string>([CollectionTables.Value]),
            MemberLocations = new EquatableArray<Diagnostics.LocationInfo>([node.Location]),
        };

    // Each member of the struct, into its record: the columns that order the items are not among them.
    private static ShapeNode OfRecords(ShapeNode node, EntityModel items, string record) =>
        node with
        {
            IsRef = true,
            Children = new EquatableArray<ShapeNode>([
                .. CollectionTables
                    .ItemMembers(items)
                    .Select(x => new ShapeNode(
                        x.Name,
                        IsRef: false,
                        new EquatableArray<ShapeNode>([]),
                        node.Location
                    )),
            ]),
            Into = new IntoTarget(record, node.Location),
        };

    private static EntityModel? ItemsOf(ShapeNode node, EntityModel entity) =>
        entity.References.FirstOrDefault(x => x.Name == node.Name)?.CollectionTable;
}
