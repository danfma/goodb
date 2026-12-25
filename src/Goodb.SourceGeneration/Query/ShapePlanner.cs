using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Plans a root-object shape (009 US1) in a single walk, so that the selected columns and the code that reads
/// them cannot disagree. A to-one reference becomes a join; a collection becomes a <see cref="CollectionItem"/>
/// whose elements are planned the same way over the collection's own columns (018).
/// </summary>
internal sealed class ShapePlanner(NamingConvention convention, EntityCatalog entities)
{
    private const string ReadOnlyList = "global::System.Collections.Generic.IReadOnlyList";

    private const string ReadOnlySet = "global::System.Collections.Generic.IReadOnlySet";

    private const string KeyedSet = "global::Goodb.Abstractions.Querying.KeyedSet";

    private const string EqualityComparer = "global::System.Collections.Generic.EqualityComparer";

    private const string Dictionary = "global::System.Collections.Generic.Dictionary";

    private const string ReadOnlyDictionary =
        "global::System.Collections.Generic.IReadOnlyDictionary";

    private const string CollectionReader = "global::Goodb.Abstractions.Querying.ICollectionReader";

    private readonly List<string> _records = [];
    private readonly List<string> _collectionDeclarations = [];

    public ShapePlan Plan(string resultType, QueryModel query, CatalogEntity entity)
    {
        var columns = new RowColumns();
        var joins = new List<SqlJoin>();

        var construct = Construct(
            resultType,
            query.Shape!.Nodes,
            new Owner(entity, query.Alias, IsRoot: true, MayBeAbsent: false),
            columns,
            joins
        );

        return new ShapePlan(
            columns.Items,
            joins,
            $"static reader => {construct}",
            _records,
            _collectionDeclarations
        );
    }

    private string Construct(
        string recordType,
        EquatableArray<ShapeNode> nodes,
        Owner owner,
        IShapeColumns columns,
        List<SqlJoin> joins
    )
    {
        var members = new List<string>();
        var arguments = new List<string>();
        var position = _records.Count;
        _records.Add(string.Empty); // an outer record is declared before the ones it nests

        foreach (var node in nodes)
        {
            var (type, read) = node.IsRef
                ? PlanReference(recordType, node, owner, columns, joins)
                : PlanScalar(node, owner, columns);

            members.Add($"{type} {Naming.ToPascalCase(node.Name)}");
            arguments.Add(read);
        }

        _records[position] = $"public sealed record {recordType}({string.Join(", ", members)});";

        return $"new {recordType}({string.Join(", ", arguments)})";
    }

    private (string Type, string Read) PlanScalar(
        ShapeNode node,
        Owner owner,
        IShapeColumns columns
    )
    {
        var property = owner.Entity.Model.Properties.First(x => x.Name == node.Name);

        return PlanValue(property, owner, columns);
    }

    private (string Type, string Read) PlanValue(
        PropertyModel property,
        Owner owner,
        IShapeColumns columns
    )
    {
        var presence =
            property.IsNullable ? ColumnPresence.Optional
            : owner.MayBeAbsent ? ColumnPresence.WithItsOwner
            : ColumnPresence.Always;

        return (
            property.IsNullable ? property.ClrType + "?" : property.ClrType,
            columns.Read(ColumnOf(owner, property), property, presence)
        );
    }

    private (string Type, string Read) PlanReference(
        string recordType,
        ShapeNode node,
        Owner owner,
        IShapeColumns columns,
        List<SqlJoin> joins
    )
    {
        var reference = owner.Entity.Model.References.First(x => x.Name == node.Name);
        var target = entities.Target(owner.Entity, reference)!;
        var type = GroupName.NestedTypeName(recordType, node.Name);

        var alias = SourceAlias.Of(node.Name, owner.Alias, owner.IsRoot);

        return reference.Kind != ReferenceKind.Ref
            ? PlanCollection(
                type,
                node,
                owner,
                reference,
                target,
                new FromItem(
                    EntityTables.Of(target.Model, target.DefaultSchema, convention),
                    alias
                ),
                columns
            )
            : PlanToOne(type, node, owner, reference, target, alias, columns, joins);
    }

    private (string Type, string Read) PlanToOne(
        string type,
        ShapeNode node,
        Owner owner,
        ReferenceModel reference,
        CatalogEntity target,
        string alias,
        IShapeColumns columns,
        List<SqlJoin> joins
    )
    {
        var mayBeAbsent = owner.MayBeAbsent || !reference.IsRequired;
        var child = new Owner(target, alias, IsRoot: false, mayBeAbsent);

        joins.Add(
            ReferenceJoin.Create(
                reference,
                owner.Alias,
                alias,
                target.Model,
                target.DefaultSchema,
                mayBeAbsent,
                convention
            )
        );

        if (reference.IsRequired)
        {
            return (type, Construct(type, node.Children, child, columns, joins));
        }

        var key = EntityColumns.SingleKey(target.Model)!;
        var isAbsent = columns.IsAbsent(ColumnOf(child, key), key.ClrType);
        var construct = Construct(type, node.Children, child, columns, joins);

        return (type + "?", $"{isAbsent} ? null : {construct}");
    }

    private (string Type, string Read) PlanCollection(
        string type,
        ShapeNode node,
        Owner owner,
        ReferenceModel reference,
        CatalogEntity target,
        FromItem source,
        IShapeColumns columns
    )
    {
        var elementColumns = new ElementColumns();
        var elementJoins = new List<SqlJoin>();
        var element = new Owner(target, source.Alias, IsRoot: false, MayBeAbsent: false);

        // One member stands for the element itself, so that there is no record.
        var (elementType, construct) = node.IsSingleMember
            ? PlanMember(node.Member, element, elementColumns)
            : (type, Construct(type, node.Children, element, elementColumns, elementJoins));

        var ownerKey = EntityColumns.SingleKey(owner.Entity.Model)!;
        var backlink = Backlinks.Of(target.Model, owner.Entity.Model, reference).Single();

        var belongsToOwner = new ComparisonExpr(
            new ColumnExpr(
                source.Alias,
                EntityColumns.ForeignKeyColumn(backlink, convention),
                GoodbType.From(ownerKey.DslType)
            ),
            ComparisonOperator.Equal,
            ColumnOf(owner, ownerKey),
            GoodbType.From(ownerKey.DslType)
        );

        var result = reference.Kind switch
        {
            ReferenceKind.Map => MapResult(
                elementType,
                construct,
                reference,
                element,
                elementColumns
            ),
            // A member that stands alone is the key, and compares as its type does.
            ReferenceKind.Set when node.IsSingleMember => SetResult(
                elementType,
                construct,
                $"{EqualityComparer}<{elementType}>.Default"
            ),
            ReferenceKind.Set => SetResult(
                elementType,
                construct,
                Comparer(elementType, reference, target)
            ),
            _ => ListResult(elementType, construct),
        };

        var collection = new CollectionItem(
            source,
            elementJoins,
            elementColumns.Expressions,
            [belongsToOwner]
        )
        {
            OrderBy =
                reference.Kind == ReferenceKind.List
                    ? new ListOrder(target, source.Alias, convention, entities).Of(reference)
                    : [],
        };

        var readerMethod = MethodScope.CollectionReaderPrefix + type;
        _collectionDeclarations.Add(EmitCollectionReader(readerMethod, result, elementColumns));

        return (result.Type, columns.ReadCollection(collection, readerMethod));
    }

    // The key is read before the reader is written, since it may select one more column.
    private CollectionResult MapResult(
        string type,
        string construct,
        ReferenceModel reference,
        Owner element,
        ElementColumns columns
    )
    {
        var member = element.Entity.Model.Properties.First(x => x.Name == reference.Key!.Member);
        var key = columns.ReadKey(ColumnOf(element, member), member);
        var arguments = $"<{member.ClrType}, {type}>";

        // 'Add' throws on a key that is there already, so that no element is lost without a word.
        return new(
            ReadOnlyDictionary + arguments,
            $"new {Dictionary}{arguments}(column0.Length)",
            "column0.Length",
            $"elements.Add({key}, {construct});"
        );
    }

    private static CollectionResult ListResult(string type, string construct) =>
        new(
            $"{ReadOnlyList}<{type}>",
            $"new {type}[column0.Length]",
            "elements.Length",
            $"elements[i] = {construct};"
        );

    // The class that compares the elements is written beside the reader that gives it to the set.
    private string Comparer(string type, ReferenceModel reference, CatalogEntity target)
    {
        // The validator plans no Set whose key cannot be read.
        var key = ElementKeyPath.Of(reference, target, entities)!;
        var (declaration, instance) = KeyComparer.Of(type, key);
        _collectionDeclarations.Add(declaration);

        return instance;
    }

    private static CollectionResult SetResult(string type, string construct, string comparer) =>
        ListResult(type, construct) with
        {
            Type = $"{ReadOnlySet}<{type}>",
            Return = $"new {KeyedSet}<{type}>(elements, {comparer})",
        };

    // A value member of the element, or the key that a reference of it holds.
    private (string Type, string Read) PlanMember(
        EquatableArray<string> path,
        Owner element,
        ElementColumns columns
    )
    {
        var model = element.Entity.Model;
        var reference = model.References.FirstOrDefault(x => x.Name == path[0]);

        if (reference is null)
        {
            return PlanValue(model.Properties.First(x => x.Name == path[0]), element, columns);
        }

        var target = entities.Target(element.Entity, reference)!;

        var key = EntityColumns.SingleKey(target.Model)! with
        {
            IsNullable = !reference.IsRequired,
        };

        var column = new ColumnExpr(
            element.Alias,
            EntityColumns.ForeignKeyColumn(reference, convention),
            GoodbType.From(key.DslType)
        );

        return (
            key.IsNullable ? key.ClrType + "?" : key.ClrType,
            columns.Read(
                column,
                key,
                key.IsNullable ? ColumnPresence.Optional : ColumnPresence.Always
            )
        );
    }

    private static string EmitCollectionReader(
        string method,
        CollectionResult result,
        ElementColumns columns
    )
    {
        var writer = new SourceWriter().Open(
            $"private static {result.Type} {method}({CollectionReader} rows)"
        );

        foreach (var declaration in columns.Declarations)
        {
            writer.Line(declaration);
        }

        writer
            .Line($"var elements = {result.Create};")
            .Open($"for (var i = 0; i < {result.Length}; i++)")
            .Line(result.Store)
            .Close()
            .Line($"return {result.Return};")
            .Close();

        return writer.ToString().TrimEnd('\n');
    }

    private ColumnExpr ColumnOf(Owner owner, PropertyModel property) =>
        new(
            owner.Alias,
            EntityColumns.ValueColumn(property, convention),
            GoodbType.From(property.DslType)
        );

    /// <summary>The entity a level of the shape reads from, under its alias.</summary>
    private sealed record Owner(CatalogEntity Entity, string Alias, bool IsRoot, bool MayBeAbsent);

    /// <summary>How a collection is typed, and how its reader creates and fills it.</summary>
    private sealed record CollectionResult(string Type, string Create, string Length, string Store)
    {
        /// <summary>What the reader gives back once the elements are stored.</summary>
        public string Return { get; init; } = "elements";
    }
}
