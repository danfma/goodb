using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Records;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The table of a collection with a table of its own (048), as an entity that no file declares: the columns of the key of
/// the owner, the key or the position, and the value or the members of the <c>record</c>. What reads and creates the
/// tables of entities reads and creates it too.
/// </summary>
internal static class CollectionTables
{
    /// <summary>The member that holds the value of a collection of values.</summary>
    public const string Value = "value";

    /// <summary>The member that holds the key of a <c>Map</c>.</summary>
    public const string Key = "key";

    /// <summary>The member that holds the position of a <c>List</c>.</summary>
    public const string Position = "position";

    /// <summary>The table of each collection of an entity that has one.</summary>
    public static IEnumerable<EntityModel> Of(EntityModel owner) =>
        owner.Collections.Select(x => Of(owner, x));

    /// <summary>What the file and the class that create the table of a collection are named after.</summary>
    public static string NameOf(EntityModel items) => items.Name.Replace('.', '_');

    /// <summary>The name of the class that creates the table of a collection.</summary>
    public static string BindingOf(EntityModel items) => NameOf(items) + "TableBinding";

    /// <summary>
    /// The members of the table that hold an item of a <c>record</c>: the key of the table is its owner and what orders
    /// the items.
    /// </summary>
    public static IEnumerable<PropertyModel> ItemMembers(EntityModel items)
    {
        var ordering = items.Constraints.First(x => x.Kind == ConstraintKind.Primary).Targets;

        return items.Properties.Where(x => !ordering.Contains(x.Name));
    }

    /// <summary>Every entity, each followed by the tables of its collections.</summary>
    public static IEnumerable<EntityModel> Beside(IEnumerable<EntityModel> entities) =>
        entities.SelectMany(x => x.IsTemplate ? [x] : Of(x).Prepend(x));

    /// <summary>
    /// The name that two members of the table would have, or null. The reference to the owner is named after it, so it
    /// can meet the key, the position, the value or a member of the <c>record</c>.
    /// </summary>
    public static string? RepeatedMember(EntityModel owner, TableCollectionModel collection)
    {
        var items = Of(owner, collection);

        return items
            .Properties.Select(x => x.Name)
            .Concat(items.References.Select(x => x.Name))
            .GroupBy(x => x, System.StringComparer.Ordinal)
            .FirstOrDefault(x => x.Count() > 1)
            ?.Key;
    }

    /// <summary>
    /// The entity as the units read it: each collection with a table is a collection of the entity that is its table,
    /// so that it is read as a collection of entities is.
    /// </summary>
    /// <param name="owner">The entity as it is declared.</param>
    /// <param name="recordOf">The C# record of a <c>record</c>, with its namespace.</param>
    public static EntityModel Readable(
        EntityModel owner,
        System.Func<RecordModel, string?> recordOf
    ) =>
        owner.IsTemplate || owner.Collections.Count == 0
            ? owner
            : owner with
            {
                References = new EquatableArray<ReferenceModel>([
                    .. owner.References,
                    .. owner.Collections.Select(x => ReferenceTo(owner, x, recordOf)),
                ]),
            };

    public static EntityModel Of(EntityModel owner, TableCollectionModel collection)
    {
        var back = new ReferenceModel(
            BackReferenceName(owner.Name),
            owner.Name,
            ReferenceKind.Ref,
            KeyType: null,
            IsRequired: true,
            collection.NameLocation,
            collection.Table.Owner,
            collection.NameLocation
        )
        {
            TargetModule = owner.Module,
            IsOfTheTable = true,
        };

        List<PropertyModel> properties =
        [
            .. Ordering(collection),
            .. collection.Record?.Members ?? [ValueMember(collection)],
        ];

        var key = new ConstraintModel(
            ConstraintKind.Primary,
            new EquatableArray<ConstraintArg>([]),
            new EquatableArray<string>([back.Name, KeyMemberOf(collection)]),
            Check: null,
            SqlName: null,
            collection.NameLocation
        );

        return new EntityModel(
            $"{owner.Name}.{collection.Name}",
            new EquatableArray<PropertyModel>([.. properties]),
            new EquatableArray<ReferenceModel>([back]),
            collection.Table.Name,
            Constraints: new EquatableArray<ConstraintModel>([key]),
            SchemaOverride: collection.Table.Schema,
            NameLocation: collection.NameLocation
        )
        {
            Module = owner.Module,
            ModuleSchema = owner.ModuleSchema,
            CollectionOwner = owner.Name,
            OwnerPolicies = owner.Policies,
            Record = collection.Record?.Name,
        };
    }

    private static ReferenceModel ReferenceTo(
        EntityModel owner,
        TableCollectionModel collection,
        System.Func<RecordModel, string?> recordOf
    )
    {
        var items = Of(owner, collection);

        var table = items with
        {
            ItemRecord = collection.Record is { } element ? recordOf(element) : null,
        };

        return new ReferenceModel(
            collection.Name,
            table.Name,
            collection.Kind,
            collection.KeyType,
            IsRequired: false,
            collection.ElementLocation,
            NameLocation: collection.NameLocation
        )
        {
            CollectionTable = table,
            TargetModule = owner.Module,
            Owner = new CollectionOwner(BackReferenceName(owner.Name), collection.NameLocation),
            Key =
                collection.Kind == ReferenceKind.Map
                    ? new CollectionKey(Key, collection.NameLocation)
                    : null,
            Order =
                collection.Kind == ReferenceKind.List
                    ? new CollectionOrder(
                        new EquatableArray<OrderMember>([
                            new OrderMember(Position, Descending: false),
                        ]),
                        collection.NameLocation
                    )
                    : null,
        };
    }

    /// <summary>What tells the items of one owner apart, beside the owner (048 FR-004).</summary>
    public static string KeyMemberOf(TableCollectionModel collection) =>
        collection.Kind switch
        {
            ReferenceKind.Map => Key,
            ReferenceKind.List => Position,
            _ => Value,
        };

    /// <summary>
    /// The name of the reference of an item to its owner, after which its columns are named: <c>order_line_id</c> for an
    /// <c>OrderLine</c>.
    /// </summary>
    public static string BackReferenceName(string owner) =>
        owner.Length == 0 ? owner : char.ToLowerInvariant(owner[0]) + owner.Substring(1);

    private static IEnumerable<PropertyModel> Ordering(TableCollectionModel collection) =>
        collection.Kind switch
        {
            ReferenceKind.Map =>
            [
                Column(Key, collection.KeyType!, collection.Table.Key, collection.NameLocation),
            ],
            ReferenceKind.List =>
            [
                Column(Position, "Int", collection.Table.Index, collection.NameLocation),
            ],
            _ => [],
        };

    private static PropertyModel ValueMember(TableCollectionModel collection) =>
        Column(Value, collection.Element, collection.Table.Value, collection.ElementLocation);

    private static PropertyModel Column(
        string member,
        string type,
        string? name,
        Diagnostics.LocationInfo location
    ) =>
        new(
            member,
            type,
            TypeMap.TryMap(type, out var clr) ? clr : type,
            IsNullable: false,
            IsPrimary: false,
            IsConcurrency: false,
            name,
            new EquatableArray<ConstraintModel>([]),
            location
        )
        {
            IsOfTheTable = true,
        };
}
