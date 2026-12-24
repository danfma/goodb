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
internal sealed class ShapePlanner(
    NamingConvention convention,
    IReadOnlyDictionary<string, (EntityModel Entity, string Schema)> entities
)
{
    private const string ReadOnlyList = "global::System.Collections.Generic.IReadOnlyList";

    private const string CollectionReader = "global::Goodb.Abstractions.Querying.ICollectionReader";

    private readonly List<string> _records = [];
    private readonly List<string> _collectionReaders = [];

    public ShapePlan Plan(string resultType, QueryModel query, EntityModel entity)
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
        var property = owner.Entity.Properties.First(x => x.Name == node.Name);

        var presence =
            property.IsNullable ? ColumnPresence.Optional
            : owner.MayBeAbsent ? ColumnPresence.WithItsOwner
            : ColumnPresence.Always;

        return (
            property.IsNullable ? property.ClrType + "?" : property.ClrType,
            columns.Read(ColumnOf(owner, property), property.ClrType, presence)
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
        var reference = owner.Entity.References.First(x => x.Name == node.Name);
        var (target, schema) = entities[reference.TargetEntity];
        var type = recordType + Naming.ToPascalCase(node.Name);

        var alias = SourceAlias.Of(node.Name, owner.Alias, owner.IsRoot);

        return reference.Kind != ReferenceKind.Ref
            ? PlanCollection(
                type,
                node,
                owner,
                target,
                new FromItem(new TableRef(schema, TableOf(target)), alias),
                columns
            )
            : PlanToOne(type, node, owner, reference, target, schema, alias, columns, joins);
    }

    private (string Type, string Read) PlanToOne(
        string type,
        ShapeNode node,
        Owner owner,
        ReferenceModel reference,
        EntityModel target,
        string schema,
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
                target,
                schema,
                mayBeAbsent,
                convention
            )
        );

        if (reference.IsRequired)
        {
            return (type, Construct(type, node.Children, child, columns, joins));
        }

        var key = target.Properties.First(x => x.IsPrimary);
        var isAbsent = columns.IsAbsent(ColumnOf(child, key), key.ClrType);
        var construct = Construct(type, node.Children, child, columns, joins);

        return (type + "?", $"{isAbsent} ? null : {construct}");
    }

    private (string Type, string Read) PlanCollection(
        string type,
        ShapeNode node,
        Owner owner,
        EntityModel target,
        FromItem source,
        IShapeColumns columns
    )
    {
        var elementColumns = new ElementColumns();
        var elementJoins = new List<SqlJoin>();
        var element = new Owner(target, source.Alias, IsRoot: false, MayBeAbsent: false);
        var construct = Construct(type, node.Children, element, elementColumns, elementJoins);
        var ownerKey = owner.Entity.Properties.First(x => x.IsPrimary);
        var backlink = Backlinks.Of(target, owner.Entity).Single();

        var belongsToOwner = new ComparisonExpr(
            new ColumnExpr(source.Alias, EntityColumns.ForeignKeyColumn(backlink, convention)),
            ComparisonOperator.Equal,
            ColumnOf(owner, ownerKey),
            GoodbType.From(ownerKey.DslType)
        );

        var collection = new CollectionItem(
            source,
            elementJoins,
            elementColumns.Expressions,
            [belongsToOwner]
        );

        var readerMethod = "Read" + type;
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
        new(
            owner.Alias,
            NamingConventions.Resolve(property.Name, property.NameOverride, convention)
        );

    private string TableOf(EntityModel entity) =>
        NamingConventions.Resolve(entity.Name, entity.NameOverride, convention);

    /// <summary>The entity a level of the shape reads from, under its alias.</summary>
    private sealed record Owner(EntityModel Entity, string Alias, bool IsRoot, bool MayBeAbsent);
}
