using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Plans a result of records, a shape (009 US1) or named values (US2), in a single walk, so that the selected
/// columns and the code that reads them cannot disagree. A to-one reference becomes a join; a collection becomes a
/// <see cref="CollectionItem"/> whose elements are planned the same way over the collection's own columns (018).
/// </summary>
internal sealed class ShapePlanner(UnitScope scope, PlanningContext context)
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
    private readonly List<string> _lists = [];

    private NamingConvention Convention => context.Convention;

    private EntityCatalog Entities => context.Entities;

    public ShapePlan Shape(string resultType, QueryModel query, CatalogEntity entity)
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

        return Result(columns, joins, construct);
    }

    /// <summary>Named values: into a generated record, or into the user's own type of <c>into</c>.</summary>
    public ShapePlan Composition(string resultType, QueryModel query)
    {
        var columns = new RowColumns();
        var joins = new List<SqlJoin>();
        var members = new List<string>();
        var arguments = new List<string>();
        var isGenerated = query.IntoType is null;
        var position = _records.Count;

        if (isGenerated)
        {
            _records.Add(string.Empty);
        }

        foreach (var member in query.Composition!.Members)
        {
            var planned = Member(resultType, member.Name, member.Value, columns, joins);

            if (planned is not { } value)
            {
                continue;
            }

            members.Add($"{value.Type} {Naming.ToPascalCase(member.Name)}");

            // The generated record declares the members in this order; a user's type may not.
            arguments.Add(
                isGenerated ? value.Read : $"{Naming.ToPascalCase(member.Name)}: {value.Read}"
            );
        }

        if (isGenerated)
        {
            _records[position] =
                $"public sealed record {resultType}({string.Join(", ", members)});";
        }

        var constructed = query.IntoType is { } into ? "global::" + into : resultType;

        return Result(columns, joins, $"new {constructed}({string.Join(", ", arguments)})");
    }

    private ShapePlan Result(RowColumns columns, List<SqlJoin> joins, string construct) =>
        new(
            columns.Items,
            joins,
            $"static reader => {construct}",
            _records,
            _collectionDeclarations
        );

    // A value of a result, which is a value of the row or a collection.
    private (string Type, string Read)? Member(
        string recordType,
        string name,
        Expression value,
        IShapeColumns columns,
        List<SqlJoin> joins
    )
    {
        scope.Joins = joins;

        if (scope.IsCollection(value))
        {
            if (columns is ElementColumns)
            {
                context.Report(DiagnosticDescriptors.NestedShapeCollection, name);

                return null;
            }

            return Collection(recordType, name, value, columns);
        }

        foreach (var used in value.DescendantsAndSelf().OfType<ParameterExpression>())
        {
            if (context.Query.Parameters.Any(x => x.Name == used.Name && x.IsOptional))
            {
                scope.Invalid(
                    used.Location,
                    $"'{used.Name}' is optional, and 'select' has no 'when' to leave it out"
                );
            }
        }

        if (new PredicateTranslator(scope).Read(value) is not { } operand)
        {
            return null;
        }

        var clrType = ClrType(operand);

        return (
            operand.CanBeNull ? clrType + "?" : clrType,
            columns.ReadValue(
                PredicateTranslator.Output(operand),
                operand.Type,
                clrType,
                operand.CanBeNull
            )
        );
    }

    private static string ClrType(Operand operand) =>
        operand.Member?.ClrType
        ?? (
            TypeMap.TryMap(operand.Type, out var clrType)
                ? clrType
                : throw new System.InvalidOperationException($"No C# type for {operand.Type.Name}.")
        );

    // A query in parentheses, or a collection of the row by its path, as a list.
    private (string Type, string Read)? Collection(
        string recordType,
        string name,
        Expression value,
        IShapeColumns columns
    )
    {
        var collections = scope.Collections!;
        var errorsBefore = context.Errors;

        if (collections.Open(value, rowName: null) is not { } rows)
        {
            return null;
        }

        try
        {
            if (rows.Query is not { Select: { IntoType: null } select })
            {
                scope.Invalid(
                    value.Location,
                    rows.Query is null
                        ? $"'{name}' names a collection; select its values with a query in parentheses"
                        : "'into' is only written on the outer query"
                );

                return null;
            }

            var elements = new ElementColumns();
            var joins = new List<SqlJoin>();
            var type = GroupName.NestedTypeName(recordType, name);
            scope.Joins = joins;

            var element = Element(type, name, rows, select, elements, joins);

            if (element is not { } planned || context.Errors > errorsBefore)
            {
                return null;
            }

            var block = rows.Stages.Assemble(
                rows.Table,
                rows.Alias,
                new Selection(elements.Items, joins, []) { Distinct = select.Distinct }
            );

            context.CheckDistinct(block);

            // The lists of a result are sources beside the rows, and beside one another.
            var besides = scope.Aliases.Concat(_lists);
            var list = context.Alias(name, besides);
            _lists.Add(list);
            var collection = new CollectionItem(block, list);
            var readerMethod = MethodScope.CollectionReaderPrefix + type;

            _collectionDeclarations.Add(
                EmitCollectionReader(
                    readerMethod,
                    ListResult(planned.Type, planned.Construct),
                    elements
                )
            );

            return (
                $"{ReadOnlyList}<{planned.Type}>",
                columns.ReadCollection(collection, readerMethod)
            );
        }
        finally
        {
            scope.Leave(rows.Outer);
        }
    }

    // What one element of a collection is, and how it is made from the columns.
    private (string Type, string Construct)? Element(
        string recordType,
        string name,
        CollectionRows rows,
        SelectModel select,
        ElementColumns columns,
        List<SqlJoin> joins
    )
    {
        if (select.Value is { } value)
        {
            return Member(recordType, name, value, columns, joins) is { } single
                ? (single.Type, single.Read)
                : null;
        }

        var owner = new Owner(rows.Entity, rows.Alias, IsRoot: false, MayBeAbsent: false);

        if (select.Shape is { } shape)
        {
            if (shape.RootAlias != rows.Name)
            {
                scope.Invalid(
                    rows.Query!.Location,
                    $"a shape is of the row of its query, '{rows.Name}'"
                );

                return null;
            }

            var isValid = new ShapeValidator(
                context.Query.Name,
                context.FilePath,
                Entities,
                context.Diagnostics
            ).Validate(shape.Nodes, rows.Entity, recordType, isElement: true);

            if (!isValid)
            {
                // Also where the schema is what is wrong, and nothing was reported here.
                context.IsUnreadable = true;

                return null;
            }

            return (recordType, Construct(recordType, shape.Nodes, owner, columns, joins));
        }

        var members =
            select.Composition?.Members.Select(x => (x.Name, x.Value)).ToList()
            ?? select.Projection.Select(x => (x.Name, (Expression)RowMember(rows, x))).ToList();

        if (members.Count == 0)
        {
            scope.Invalid(
                rows.Query!.Location,
                $"select the values of '{rows.Name}' that the result has, as '{{ {rows.Name}.id }}'"
            );

            return null;
        }

        return Record(recordType, members, columns, joins);
    }

    internal static NameExpression RowMember(CollectionRows rows, SelectedMember member)
    {
        var location = member.Location ?? rows.Query!.Location;

        return new NameExpression(
            new EquatableArray<NameSegment>([
                new NameSegment(rows.Name, location),
                new NameSegment(member.Name, location),
            ]),
            location
        );
    }

    private (string Type, string Construct) Record(
        string recordType,
        IReadOnlyList<(string Name, Expression Value)> members,
        ElementColumns columns,
        List<SqlJoin> joins
    )
    {
        var declarations = new List<string>();
        var arguments = new List<string>();

        foreach (var (name, value) in members)
        {
            if (Member(recordType, name, value, columns, joins) is { } member)
            {
                declarations.Add($"{member.Type} {Naming.ToPascalCase(name)}");
                arguments.Add(member.Read);
            }
        }

        _records.Add($"public sealed record {recordType}({string.Join(", ", declarations)});");

        return (recordType, $"new {recordType}({string.Join(", ", arguments)})");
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
            var planned =
                node.Value is { } value ? Member(recordType, node.Name, value, columns, joins)
                : node.IsRef ? PlanReference(recordType, node, owner, columns, joins)
                : PlanScalar(node, owner, columns);

            if (planned is not var (type, read))
            {
                continue;
            }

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
        var target = Entities.Target(owner.Entity, reference)!;
        var type = GroupName.NestedTypeName(recordType, node.Name);

        var alias = SourceAlias.Of(node.Name, owner.Alias, owner.IsRoot);

        return reference.Kind != ReferenceKind.Ref
            ? PlanCollection(
                type,
                node,
                owner,
                reference,
                target,
                new TableSource(
                    EntityTables.Of(target.Model, target.DefaultSchema, Convention),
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
                Convention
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
        TableSource source,
        IShapeColumns columns
    )
    {
        var elementColumns = new ElementColumns();
        var elementJoins = new List<SqlJoin>();
        var element = new Owner(target, source.Alias!, IsRoot: false, MayBeAbsent: false);

        // One member stands for the element itself, so that there is no record.
        var (elementType, construct) = node.IsSingleMember
            ? PlanMember(node.Member, element, elementColumns)
            : (type, Construct(type, node.Children, element, elementColumns, elementJoins));

        var ownerKey = EntityColumns.SingleKey(owner.Entity.Model)!;
        var backlink = Backlinks.Of(target.Model, owner.Entity.Model, reference).Single();

        var belongsToOwner = new ComparisonExpr(
            new ColumnExpr(
                source.Alias,
                EntityColumns.ForeignKeyColumn(backlink, Convention),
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

        var order = new ListOrder(target, source.Alias!, Convention, Entities).OwnOrder(reference);

        var rows = new SelectBlock(
            source,
            [.. elementColumns.Expressions.Select(x => new ExpressionItem(x))]
        )
        {
            Joins = elementJoins,
            Where = [belongsToOwner],
            OrderBy = order,
            IsOrderTotal = order.Count > 0,
        };

        var collection = new CollectionItem(rows, source.Alias!);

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
            $"new {ArrayOf(type, "column0.Length")}",
            "elements.Length",
            $"elements[i] = {construct};"
        );

    // The class that compares the elements is written beside the reader that gives it to the set.
    private string Comparer(string type, ReferenceModel reference, CatalogEntity target)
    {
        // The validator plans no Set whose key cannot be read.
        var key = ElementKeyPath.Of(reference, target, Entities)!;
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

        var target = Entities.Target(element.Entity, reference)!;

        var key = EntityColumns.SingleKey(target.Model)! with
        {
            IsNullable = !reference.IsRequired,
        };

        var column = new ColumnExpr(
            element.Alias,
            EntityColumns.ForeignKeyColumn(reference, Convention),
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

    // The length of an array of arrays goes into the first brackets.
    private static string ArrayOf(string element, string length)
    {
        var bracket = element.IndexOf('[');

        return bracket < 0
            ? $"{element}[{length}]"
            : $"{element.Substring(0, bracket)}[{length}]{element.Substring(bracket)}";
    }

    private ColumnExpr ColumnOf(Owner owner, PropertyModel property) =>
        new(
            owner.Alias,
            EntityColumns.ValueColumn(property, Convention),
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
