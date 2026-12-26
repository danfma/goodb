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
    private readonly List<RecordPlan?> _records = [];
    private readonly List<CollectionDeclaration> _collectionDeclarations = [];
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
            joins,
            query.IntoType
        );

        return Result(columns, joins, construct);
    }

    /// <summary>Named values: into a generated record, or into the user's own type of <c>into</c>.</summary>
    public ShapePlan Composition(string resultType, QueryModel query)
    {
        var columns = new RowColumns();
        var joins = new List<SqlJoin>();
        var members = new List<RecordMember>();
        var arguments = new List<ConstructionArgument>();
        var isGenerated = query.IntoType is null;
        var position = _records.Count;

        if (isGenerated)
        {
            _records.Add(null);
        }

        foreach (var member in query.Composition!.Members)
        {
            var planned = Member(resultType, member.Name, member.Value, columns, joins);

            if (planned is not { } value)
            {
                continue;
            }

            members.Add(new RecordMember(member.Name, value.Type));

            // The generated record declares the members in this order; a user's type may not.
            arguments.Add(new ConstructionArgument(isGenerated ? null : member.Name, value.Read));
        }

        if (isGenerated)
        {
            _records[position] = new RecordPlan(resultType, members);
        }

        return Result(
            columns,
            joins,
            new Construction(query.IntoType ?? resultType, !isGenerated, arguments)
        );
    }

    private ShapePlan Result(RowColumns columns, List<SqlJoin> joins, ResultValue result) =>
        new(
            columns.Items,
            joins,
            result,
            // Every place that was taken is filled before the plan is made.
            [.. _records.Select(x => x!)],
            _collectionDeclarations
        );

    // A value of a result, which is a value of the row or a collection.
    private (ResultType Type, ResultValue Read)? Member(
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

        // The parser says that there is no such type.
        if (ClrType(operand) is not { } clrType)
        {
            context.IsUnreadable = true;

            return null;
        }

        return (
            new NamedResultType(clrType, operand.CanBeNull),
            columns.ReadValue(
                PredicateTranslator.Output(operand),
                operand.Type,
                clrType,
                operand.CanBeNull
            )
        );
    }

    // The type of what a node builds: its record, or that of its 'into'.
    private static string TypeName(string recordType, string? into) =>
        into is null ? recordType : "global::" + into;

    // The members of a generated record are declared in the order of the arguments; a user's type may not declare them so.
    private static ConstructionArgument Argument(string member, ResultValue value, string? into) =>
        new(into is null ? null : member, value);

    private static string? ClrType(Operand operand) =>
        operand.Member?.ClrType ?? (TypeMap.TryMap(operand.Type, out var clrType) ? clrType : null);

    // A query in parentheses, or a collection of the row by its path, as a list.
    private (ResultType Type, ResultValue Read)? Collection(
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
            if (rows.Query is not { Select: { } select })
            {
                scope.Invalid(
                    value.Location,
                    $"'{name}' names a collection; select its values with a query in parentheses"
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

            var reader = new CollectionReaderPlan(
                type,
                new ListResultType(planned.Type),
                planned.Type,
                planned.Construct,
                elements.Types
            );

            _collectionDeclarations.Add(reader);

            return (reader.Type, columns.ReadCollection(collection, type));
        }
        finally
        {
            scope.Leave(rows.Outer);
        }
    }

    // What one element of a collection is, and how it is made from the columns.
    private (ResultType Type, ResultValue Construct)? Element(
        string recordType,
        string name,
        CollectionRows rows,
        SelectModel select,
        ElementColumns columns,
        List<SqlJoin> joins
    )
    {
        if (select.IntoLocation is { } target)
        {
            context.PlannedTargets.Add(target);

            if (select.Shape is null && select.Composition is null)
            {
                context.Report(DiagnosticDescriptors.IntoWithoutObject, target);

                return null;
            }
        }

        if (select.Value is { } value)
        {
            return Member(recordType, name, value, columns, joins) is { } single
                ? (single.Type, single.Read)
                : null;
        }

        var owner = new Owner(rows.Entity, rows.Alias, IsRoot: false, MayBeAbsent: false);

        if (select.Shape is { } shape)
        {
            var isValid = new ShapeValidator(
                context.Query.Name,
                Entities,
                context.Diagnostics,
                context.Names
            ).Validate(shape.Nodes, rows.Entity, recordType, isElement: true);

            if (!isValid)
            {
                // Also where the schema is what is wrong, and nothing was reported here.
                context.IsUnreadable = true;

                return null;
            }

            return (
                new NamedResultType(TypeName(recordType, select.IntoType)),
                Construct(recordType, shape.Nodes, owner, columns, joins, select.IntoType)
            );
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

        return Record(recordType, members, columns, joins, select.IntoType);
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

    private (ResultType Type, ResultValue Construct) Record(
        string recordType,
        IReadOnlyList<(string Name, Expression Value)> members,
        ElementColumns columns,
        List<SqlJoin> joins,
        string? into
    )
    {
        var declarations = new List<RecordMember>();
        var arguments = new List<ConstructionArgument>();

        foreach (var (name, value) in members)
        {
            if (Member(recordType, name, value, columns, joins) is { } member)
            {
                declarations.Add(new RecordMember(name, member.Type));
                arguments.Add(Argument(name, member.Read, into));
            }
        }

        if (into is null)
        {
            _records.Add(new RecordPlan(recordType, declarations));
        }

        return (
            new NamedResultType(TypeName(recordType, into)),
            new Construction(into ?? recordType, into is not null, arguments)
        );
    }

    private Construction Construct(
        string recordType,
        EquatableArray<ShapeNode> nodes,
        Owner owner,
        IShapeColumns columns,
        List<SqlJoin> joins,
        string? into
    )
    {
        var members = new List<RecordMember>();
        var arguments = new List<ConstructionArgument>();
        var position = _records.Count;

        if (into is null)
        {
            _records.Add(null); // an outer record is declared before the ones it nests
        }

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

            members.Add(new RecordMember(node.Name, type));
            arguments.Add(Argument(node.Name, read, into));
        }

        if (into is null)
        {
            _records[position] = new RecordPlan(recordType, members);
        }

        return new Construction(into ?? recordType, into is not null, arguments);
    }

    private (ResultType Type, ResultValue Read) PlanScalar(
        ShapeNode node,
        Owner owner,
        IShapeColumns columns
    )
    {
        var property = owner.Entity.Model.Properties.First(x => x.Name == node.Name);

        return PlanValue(property, owner, columns);
    }

    private (ResultType Type, ResultValue Read) PlanValue(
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
            new NamedResultType(property.ClrType, property.IsNullable),
            columns.Read(ColumnOf(owner, property), property, presence)
        );
    }

    private (ResultType Type, ResultValue Read) PlanReference(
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

    private (ResultType Type, ResultValue Read) PlanToOne(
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
                Entities.ColumnsOf(owner.Entity, reference, Convention),
                owner.Alias,
                alias,
                target.Model,
                target.DefaultSchema,
                mayBeAbsent,
                Convention
            )
        );

        var typeName = TypeName(type, node.IntoType);

        if (reference.IsRequired)
        {
            return (
                new NamedResultType(typeName),
                Construct(type, node.Children, child, columns, joins, node.IntoType)
            );
        }

        // A row that is not there has no first column of its key.
        var key = Entities.KeyOf(target, Convention).Columns[0];

        var isAbsent = columns.IsAbsent(
            new ColumnExpr(child.Alias, key.Column, GoodbType.From(key.DslType)),
            EntityKeyProperties.ClrType(key.DslType)
        );

        var construct = Construct(type, node.Children, child, columns, joins, node.IntoType);

        return (
            new NamedResultType(typeName, IsNullable: true),
            new PresentValue(isAbsent, construct)
        );
    }

    private (ResultType Type, ResultValue Read) PlanCollection(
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
            : (
                new NamedResultType(TypeName(type, node.IntoType)),
                (ResultValue)Construct(
                    type,
                    node.Children,
                    element,
                    elementColumns,
                    elementJoins,
                    node.IntoType
                )
            );

        var backlink = Backlinks.Of(target.Model, owner.Entity.Model, reference).Single();
        var owned = Entities.ColumnsOf(target, backlink, Convention);

        var belongsToOwner = new OwnedCollection(
            target,
            reference,
            backlink,
            owner.Alias,
            owned
        ).Correlation(source.Alias!);

        var key = KeyOf(reference, element, elementColumns);

        var comparesByKey = reference.Kind == ReferenceKind.Set && !node.IsSingleMember;

        if (comparesByKey)
        {
            // The validator plans no Set whose key cannot be read.
            var members = ElementKeyPath.Of(reference, target, Entities)!;

            _collectionDeclarations.Add(
                new KeyComparerPlan(type, members)
                {
                    UserType = node.IntoType is null ? null : TypeNameOf(elementType),
                }
            );
        }

        var result = ResultTypeOf(reference.Kind, elementType, key?.ClrType);

        var order = new ListOrder(target, source.Alias!, Convention, Entities).OwnOrder(reference);

        var rows = new SelectBlock(
            source,
            [.. elementColumns.Expressions.Select(x => new ExpressionItem(x))]
        )
        {
            Joins = [.. elementJoins],
            Where = [belongsToOwner],
            OrderBy = [.. order],
            IsOrderTotal = order.Count > 0,
        };

        var collection = new CollectionItem(rows, source.Alias!);

        _collectionDeclarations.Add(
            new CollectionReaderPlan(type, result, elementType, construct, elementColumns.Types)
            {
                Key = key?.Read,
                ComparesByKey = comparesByKey,
            }
        );

        return (result, columns.ReadCollection(collection, type));
    }

    // The type of the collection; only a map has a key type.
    private static ResultType ResultTypeOf(
        ReferenceKind kind,
        ResultType element,
        string? keyType
    ) =>
        kind switch
        {
            ReferenceKind.Map => new MapResultType(keyType!, element),
            ReferenceKind.Set => new SetResultType(element),
            _ => new ListResultType(element),
        };

    // Only a map has a key.
    private (string ClrType, ResultValue Read)? KeyOf(
        ReferenceModel reference,
        Owner element,
        ElementColumns columns
    ) => reference.Kind == ReferenceKind.Map ? MapKey(reference, element, columns) : null;

    // The key is read before the reader is planned, since it may select one more column.
    private (string ClrType, ResultValue Read) MapKey(
        ReferenceModel reference,
        Owner element,
        ElementColumns columns
    )
    {
        var member = element.Entity.Model.Properties.First(x => x.Name == reference.Key!.Member);

        return (member.ClrType, columns.ReadKey(ColumnOf(element, member), member));
    }

    // The elements of a Set are compared, whose types are names.
    private static string TypeNameOf(ResultType type) => ((NamedResultType)type).Name;

    // A value member of the element, or the key that a reference of it holds.
    private (ResultType Type, ResultValue Read) PlanMember(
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
            new NamedResultType(key.ClrType, key.IsNullable),
            columns.Read(
                column,
                key,
                key.IsNullable ? ColumnPresence.Optional : ColumnPresence.Always
            )
        );
    }

    private ColumnExpr ColumnOf(Owner owner, PropertyModel property) =>
        new(
            owner.Alias,
            EntityColumns.ValueColumn(property, Convention),
            GoodbType.From(property.DslType)
        );

    /// <summary>The entity a level of the shape reads from, under its alias.</summary>
    private sealed record Owner(CatalogEntity Entity, string Alias, bool IsRoot, bool MayBeAbsent);
}
