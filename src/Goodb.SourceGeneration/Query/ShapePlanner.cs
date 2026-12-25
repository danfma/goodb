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

    private const string CollectionReader = "global::Goodb.Abstractions.Querying.ICollectionReader";

    private readonly List<string> _records = [];
    private readonly List<string> _collectionReaders = [];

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
            _collectionReaders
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
                target,
                new TableSource(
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
        CatalogEntity target,
        TableSource source,
        IShapeColumns columns
    )
    {
        var elementColumns = new ElementColumns();
        var elementJoins = new List<SqlJoin>();
        var element = new Owner(target, source.Alias!, IsRoot: false, MayBeAbsent: false);
        var construct = Construct(type, node.Children, element, elementColumns, elementJoins);
        var ownerKey = EntityColumns.SingleKey(owner.Entity.Model)!;
        var backlink = Backlinks.Of(target.Model, owner.Entity.Model).Single();

        var belongsToOwner = new ComparisonExpr(
            new ColumnExpr(source.Alias, EntityColumns.ForeignKeyColumn(backlink, convention)),
            ComparisonOperator.Equal,
            ColumnOf(owner, ownerKey),
            GoodbType.From(ownerKey.DslType)
        );

        var rows = new SelectBlock(
            source,
            [.. elementColumns.Expressions.Select(x => new ExpressionItem(x))]
        )
        {
            Joins = elementJoins,
            Where = [belongsToOwner],
        };

        var collection = new CollectionItem(rows, source.Alias!);

        var readerMethod = MethodScope.CollectionReaderPrefix + type;
        _collectionReaders.Add(EmitCollectionReader(readerMethod, type, construct, elementColumns));

        return ($"{ReadOnlyList}<{type}>", columns.ReadCollection(collection, readerMethod));
    }

    private static string EmitCollectionReader(
        string method,
        string type,
        string construct,
        ElementColumns columns
    )
    {
        var writer = new SourceWriter().Open(
            $"private static {ReadOnlyList}<{type}> {method}({CollectionReader} rows)"
        );

        foreach (var declaration in columns.Declarations)
        {
            writer.Line(declaration);
        }

        writer
            .Line($"var elements = new {type}[column0.Length];")
            .Open("for (var i = 0; i < elements.Length; i++)")
            .Line($"elements[i] = {construct};")
            .Close()
            .Line("return elements;")
            .Close();

        return writer.ToString().TrimEnd('\n');
    }

    private ColumnExpr ColumnOf(Owner owner, PropertyModel property) =>
        new(owner.Alias, EntityColumns.ValueColumn(property, convention));

    /// <summary>The entity a level of the shape reads from, under its alias.</summary>
    private sealed record Owner(CatalogEntity Entity, string Alias, bool IsRoot, bool MayBeAbsent);
}
