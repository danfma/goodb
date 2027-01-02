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
    private readonly HashSet<LocationInfo> _plannedQueries = [];
    private readonly HashSet<LocationInfo> _refusedQueries = [];
    private readonly HashSet<LocationInfo> _refusedShapes = [];

    private NamingConvention Convention => context.Convention;

    private EntityCatalog Entities => context.Entities;

    private RowMembers RowMembers => Entities.Functions.Written.RowMembers;

    public ShapePlan Shape(string resultType, QueryModel query, CatalogEntity entity) =>
        Shape(resultType, query, entity, query.Shape!.Nodes);

    /// <summary>A projection that reads what only a shape can, as the collections of values of an entity (047).</summary>
    public ShapePlan Projection(string resultType, QueryModel query, CatalogEntity entity) =>
        Shape(resultType, query, entity, NodesOf(query));

    /// <summary>The members that a projection names, as the nodes of a shape.</summary>
    public static EquatableArray<ShapeNode> NodesOf(QueryModel query) =>
        new([
            .. query.ProjectionFields.Select(x => new ShapeNode(
                x.Name,
                false,
                new EquatableArray<ShapeNode>([]),
                x.Location ?? query.Body.Location
            )),
        ]);

    /// <summary>
    /// The query with the members that a projection names as those of a shape, whose plan says what each of them is.
    /// </summary>
    public static QueryModel AsShape(QueryModel query) =>
        query.IsProjection
            ? query with
            {
                Body = query.Body with
                {
                    Select = query.Body.Select with
                    {
                        Projection = new EquatableArray<SelectedMember>([]),
                        Shape = new SelectShape(NodesOf(query)),
                    },
                },
            }
            : query;

    private ShapePlan Shape(
        string resultType,
        QueryModel query,
        CatalogEntity entity,
        EquatableArray<ShapeNode> nodes
    )
    {
        var columns = new RowColumns();
        var joins = new List<SqlJoin>();

        var construct = Construct(
            resultType,
            nodes,
            new Owner(entity, new PathRow(query.Alias, IsRoot: true, MayBeAbsent: false))
            {
                Path = query.Alias,
            },
            columns,
            joins,
            query.Body.Select.Into
        );

        return Result(columns, joins, construct);
    }

    /// <summary>Named values: into a generated record, or into the user's own type of <c>into</c>.</summary>
    public ShapePlan Composition(string resultType, QueryModel query)
    {
        var columns = new RowColumns();
        var joins = new List<SqlJoin>();
        var built = Built(resultType, query.IntoType);
        var (_, construct) = Record(built, query.Composition!.Members, columns, joins);

        return Result(columns, joins, construct);
    }

    /// <summary>One value selected without a wrapper record (042, 056).</summary>
    public ShapePlan? SingleValue(string resultType, QueryModel query)
    {
        var columns = new RowColumns();
        var joins = new List<SqlJoin>();
        var member = query.Composition!.Members[0];

        var planned = scope.IsCollection(member.Value)
            ? Collection(
                resultType,
                member.Name,
                member.Value,
                columns,
                elementTypeOverride: resultType
            )
            : Member(resultType, member.Name, member.Value, columns, joins);

        if (planned is not var (type, read))
        {
            return null;
        }

        return Result(columns, joins, read) with
        {
            ValueType = type,
        };
    }

    private ShapePlan Result(RowColumns columns, List<SqlJoin> joins, ResultValue result) =>
        new(
            columns.Items,
            joins,
            result,
            // Every place that was taken is filled before the plan is made.
            [.. _records.Select(x => x!)],
            _collectionDeclarations
        )
        {
            PlannedQueries = _plannedQueries,
        };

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

        if (scope.IsWholeItem(value))
        {
            return WholeItem(value, columns);
        }

        if (scope.IsReadValues(value) && columns is not ElementColumns)
        {
            return ReadValues(recordType, name, value, columns);
        }

        if (scope.IsCollection(value))
        {
            if (columns is ElementColumns)
            {
                context.Report(DiagnosticDescriptors.NestedShapeCollection, name);

                return null;
            }

            return Collection(recordType, name, value, columns);
        }

        if (scope.IsKey(value.Unwrapped))
        {
            return PlanKeyExpression(value, columns);
        }

        return new PredicateTranslator(scope).Read(value) is { } operand
            ? ValueOf(operand, columns, ColumnPresence.Always)
            : null;
    }

    // What a value is read into; 'presence' is that of one that its row always has.
    private (ResultType Type, ResultValue Read)? ValueOf(
        Operand operand,
        IShapeColumns columns,
        ColumnPresence presence
    )
    {
        // The parser says that there is no such type.
        if (ClrType(operand) is not { } clrType)
        {
            context.IsUnreadable = true;

            return null;
        }

        var converted = operand.CSharp;

        return (
            new NamedResultType(converted?.TypeName ?? clrType, operand.CanBeNull),
            columns.ReadValue(
                PredicateTranslator.Output(operand),
                operand.Type,
                converted?.DatabaseTypeName ?? clrType,
                operand.CanBeNull ? ColumnPresence.Optional : presence,
                converted
            )
        );
    }

    // A collection of values that an entity holds, by its path or by a 'let' of it.
    private (ResultType Type, ResultValue Read)? ReadValues(
        string recordType,
        string name,
        Expression value,
        IShapeColumns columns
    )
    {
        if (scope.Collections!.Owned(value) is not { } owned)
        {
            return null;
        }

        var type = GroupName.NestedTypeName(recordType, name);

        return PlanCollection(
            type,
            new ShapeNode(name, true, new EquatableArray<ShapeNode>([]), value.Location),
            owned,
            SourceOf(owned.Entity, context.Alias(name, scope.Aliases)),
            columns
        );
    }

    private TableSource SourceOf(CatalogEntity entity, string alias) =>
        new(EntityTables.Of(entity.Model, entity.DefaultSchema, Convention), alias);

    // The row of an item, which a 'let' named or which is joined here.
    private RowSymbol? ItemRow(Expression value)
    {
        if (scope.ItemNamed(value) is not { } named)
        {
            return value.Unwrapped is ItemExpression item ? scope.Collections!.ItemRow(item) : null;
        }

        scope.Say(((NameExpression)value.Unwrapped).Segments[0], named);

        return named;
    }

    // The entity of an item as its class, null where there is no item of the key.
    private (ResultType Type, ResultValue Read)? WholeItem(Expression value, IShapeColumns columns)
    {
        if (
            ItemRow(value) is not { } row
            || PresenceOf(row, value.Location, columns) is not { } isAbsent
        )
        {
            return null;
        }

        var element = new Owner(
            row.Entity,
            new PathRow(row.SqlAlias, IsRoot: false, MayBeAbsent: true)
        );

        var members = row
            .Entity.Model.Properties.Select(x => new ConstructionArgument(
                x.Name,
                PlanValue(x, element, columns).Read
            ))
            .ToList();

        foreach (var reference in EntityColumns.ToOne(row.Entity.Model))
        {
            if (HeldKey(element, reference, columns) is { } keyArg)
            {
                members.Add(keyArg);
            }
        }

        var type = row.Entity.ClrName;

        return (
            new NamedResultType(type, IsNullable: true),
            new PresentValue(isAbsent, new EntityConstruction(type, members))
        );
    }

    // Projects a key expression (reference, key parameter, or `let`) as its typed key struct (086).
    private (ResultType Type, ResultValue Read)? PlanKeyExpression(
        Expression value,
        IShapeColumns columns
    )
    {
        if (
            new PredicateTranslator(scope).ReadCompleteKey(value) is not { Key: { } key } operand
            || key.Parts.Count == 0
        )
        {
            return null;
        }

        var clrKeyType = key.Entity.Qualify(key.KeyType.Name);

        var partPresence = operand.CanBeNull ? ColumnPresence.WithItsOwner : ColumnPresence.Always;

        var arguments = new List<ConstructionArgument>(key.Parts.Count);

        for (var i = 0; i < key.Parts.Count; i++)
        {
            var part = key.KeyType.Parts[i];
            var partOperand = key.Parts[i];

            var read = columns.ReadValue(
                PredicateTranslator.Output(partOperand),
                partOperand.Type,
                part.CSharp?.DatabaseTypeName ?? EntityKeyProperties.ClrType(part.DslType),
                partPresence,
                part.CSharp
            );

            arguments.Add(new ConstructionArgument(null, read));
        }

        var construct = new Construction(clrKeyType, IsUserType: false, arguments)
        {
            Key = new SelectedKey(key.Entity, key.KeyType),
        };

        if (!operand.CanBeNull)
        {
            return (new NamedResultType(clrKeyType, IsNullable: false), construct);
        }

        var absences =
            key.PresenceGuards.Count > 0
                ? key
                    .PresenceGuards.Select(g =>
                        columns.IsAbsent(
                            g,
                            g.Stored.Value,
                            EntityKeyProperties.ClrType(g.Stored.Value.Name)
                        )
                    )
                    .ToList()
                :
                [
                    columns.IsAbsent(
                        PredicateTranslator.Output(key.Parts[0]),
                        key.Parts[0].Type,
                        key.KeyType.Parts[0].CSharp?.DatabaseTypeName
                            ?? EntityKeyProperties.ClrType(key.KeyType.Parts[0].DslType)
                    ),
                ];

        var guarded = Enumerable
            .Reverse(absences)
            .Aggregate(
                (ResultValue)construct,
                (current, isAbsent) => new PresentValue(isAbsent, current, NullableType: clrKeyType)
            );

        return (new NamedResultType(clrKeyType, IsNullable: true), guarded);
    }

    // The typed key that a row holds of a to-one reference, assembled into the entity's key property (086). None of one
    // that the schema refuses, which a unit that selects the whole row does not name.
    private ConstructionArgument? HeldKey(
        Owner element,
        ReferenceModel reference,
        IShapeColumns columns
    ) =>
        !reference.IsRefused && PlanReferenceKey(element, reference, columns) is { } planned
            ? new ConstructionArgument(reference.Name, planned.Read)
            : null;

    private (ResultType Type, ResultValue Read)? PlanReferenceKey(
        Owner element,
        ReferenceModel reference,
        IShapeColumns columns
    )
    {
        if (Entities.ReferenceKeyOf(element.Entity, reference, Convention) is not { } resolved)
        {
            return null;
        }

        var partPresence = reference.IsRequired
            ? PresenceIn(element, isNullable: false)
            : ColumnPresence.WithItsOwner;

        if (resolved.BoundParts.Count != resolved.KeyType.Parts.Count)
        {
            return null;
        }

        var arguments = new List<ConstructionArgument>(resolved.BoundParts.Count);

        foreach (var (_, matched) in resolved.BoundParts)
        {
            var read = columns.ReadValue(
                new ColumnExpr(element.Alias, matched.Column, matched.Stored),
                matched.Stored.Value,
                EntityKeyProperties.ClrType(matched.DslType),
                partPresence,
                matched.CSharp
            );

            arguments.Add(new ConstructionArgument(null, read));
        }

        var construct = new Construction(resolved.ClrKeyType, IsUserType: false, arguments)
        {
            Key = new SelectedKey(resolved.Target, resolved.KeyType),
        };

        if (reference.IsRequired)
        {
            return (new NamedResultType(resolved.ClrKeyType, IsNullable: false), construct);
        }

        var held = HeldBy(element, reference);
        var absences = AbsencesInRow(held, element.Alias, columns);

        var guarded = Enumerable
            .Reverse(absences)
            .Aggregate(
                (ResultValue)construct,
                (value, isAbsent) =>
                    new PresentValue(isAbsent, value, NullableType: resolved.ClrKeyType)
            );

        return (new NamedResultType(resolved.ClrKeyType, IsNullable: true), guarded);
    }

    private ResultValue? PresenceOf(RowSymbol row, LocationInfo location, IShapeColumns columns)
    {
        if (scope.PresenceColumn(row.Entity) is not var (column, stored))
        {
            scope.Report(
                DiagnosticDescriptors.InvalidItemRead,
                location,
                $"'{row.Entity.Model.Name}' has no required member that says whether the item is there"
            );

            return null;
        }

        return columns.IsAbsent(
            new ColumnExpr(row.SqlAlias, column, stored),
            stored.Value,
            EntityKeyProperties.ClrType(stored.Value.Name)
        );
    }

    // The query that has the shape is planned for each member that reads a 'let', and what refuses the shape is said once.
    private (ResultType Type, ResultValue Read)? PlanItemOnce(
        string recordType,
        ShapeNode node,
        IShapeColumns columns,
        List<SqlJoin> joins
    )
    {
        var location = node.Value!.Location;

        if (_refusedShapes.Contains(location))
        {
            return null;
        }

        var planned = PlanItem(recordType, node, columns, joins);

        if (planned is null)
        {
            _refusedShapes.Add(location);
        }

        return planned;
    }

    // 'name = map[key] { … }': the shape of the entity of the item, null where there is none.
    private (ResultType Type, ResultValue Read)? PlanItem(
        string recordType,
        ShapeNode node,
        IShapeColumns columns,
        List<SqlJoin> joins
    )
    {
        var value = node.Value!;
        scope.Joins = joins;

        if (!scope.IsWholeItem(value))
        {
            scope.Report(
                DiagnosticDescriptors.InvalidItemRead,
                value.Location,
                "only an item of a map of entities takes a shape"
            );

            return null;
        }

        if (ItemRow(value) is not { } row)
        {
            return null;
        }

        var type = GroupName.NestedTypeName(recordType, node.Name);

        var isValid = new ShapeValidator(
            context.Query.Name,
            Entities,
            context.Diagnostics,
            context.Names
        ).Validate(node.Children, row.Entity, type, node.Into, isElement: true);

        if (!isValid || PresenceOf(row, value.Location, columns) is not { } isAbsent)
        {
            context.IsUnreadable = true;

            return null;
        }

        var element = new Owner(
            row.Entity,
            new PathRow(row.SqlAlias, IsRoot: false, MayBeAbsent: true)
        );

        var construct = Construct(type, node.Children, element, columns, joins, node.Into);
        var typeName = Built(type, node.Into?.TypeName).Name;

        return (
            new NamedResultType(typeName, IsNullable: true),
            new PresentValue(isAbsent, construct)
        );
    }

    private static string? ClrType(Operand operand) =>
        operand.Member?.ClrType ?? (TypeMap.TryMap(operand.Type, out var clrType) ? clrType : null);

    // A query in parentheses, or a collection of the row by its path, as a list.
    private (ResultType Type, ResultValue Read)? Collection(
        string recordType,
        string name,
        Expression value,
        IShapeColumns columns,
        string? elementTypeOverride = null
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

            // A query that a 'let' names is planned for each member that reads it; what refuses its 'into' or its names is
            // said once.
            if (_refusedQueries.Contains(rows.Query.Location))
            {
                return null;
            }

            var elements = new ElementColumns();
            var joins = new List<SqlJoin>();
            var type = elementTypeOverride ?? GroupName.NestedTypeName(recordType, name);
            scope.Joins = joins;

            var element = Element(type, name, rows, select, elements, joins);

            if (element is not { } planned || context.Errors > errorsBefore)
            {
                if (select.Targets.Any())
                {
                    _refusedQueries.Add(rows.Query.Location);
                }

                return null;
            }

            var block = rows.Stages.Assemble(
                rows.Table,
                rows.Alias,
                new Selection(elements.Items, joins, []) { Distinct = select.Distinct }
            );

            context.CheckDistinct(block);

            if (select.One is { } one)
            {
                CheckOne(one, select.Value, rows, planned.Type);
            }

            // The lists of a result are sources beside the rows, and beside one another.
            var besides = scope.Aliases.Concat(_lists);
            var list = context.Alias(name, besides);
            _lists.Add(list);
            var collection = new CollectionItem(block, list);

            var reader = new CollectionReaderPlan(
                type,
                select.One is null
                    ? new ListResultType(planned.Type)
                    : new SingleResultType(planned.Type),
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

    // ORM707 where a 'select one' in parentheses may give several rows, and ORM150 where its null would say two things.
    private void CheckOne(
        LocationInfo one,
        Expression? value,
        CollectionRows rows,
        ResultType element
    )
    {
        var proof = new OneRowProof(Entities, Convention, scope.Binds, rows.Outer.Aliases);

        var source = new ReadRow(rows.Alias, rows.Table is TableSource ? rows.Entity : null);

        if (proof.OfQuery(rows.Stages, source) is { } several)
        {
            context.Diagnostics.Add(several.At(one, $"Query '{context.Query.Name}'"));
        }

        if (element.IsNullable)
        {
            context.Diagnostics.Add(
                LoneOptionalMember.At(
                    one,
                    $"Query '{context.Query.Name}'",
                    "select one",
                    value?.Unwrapped is NameExpression written ? written.Path : "…"
                )
            );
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
        _plannedQueries.Add(rows.Query!.Location);

        if (select is { Into: { } target, Shape: null, Composition: null })
        {
            context.Report(DiagnosticDescriptors.IntoWithoutObject, target.Location);

            // Nothing is planned of it, so that what is wrong here is all that is said.
            context.IsUnreadable = true;

            return null;
        }

        if (select.Value is { } value)
        {
            return Member(recordType, name, value, columns, joins) is { } single
                ? (single.Type, single.Read)
                : null;
        }

        var owner = new Owner(
            rows.Entity,
            new PathRow(rows.Alias, IsRoot: false, MayBeAbsent: false)
        )
        {
            Path = rows.Name,
        };

        if (select.Shape is { } shape)
        {
            var isValid = new ShapeValidator(
                context.Query.Name,
                Entities,
                context.Diagnostics,
                context.Names
            ).Validate(shape.Nodes, rows.Entity, recordType, select.Into, isElement: true);

            if (!isValid)
            {
                // Also where the schema is what is wrong, and nothing was reported here.
                context.IsUnreadable = true;
                _refusedQueries.Add(rows.Query!.Location);

                return null;
            }

            return (
                new NamedResultType(Built(recordType, select.Into?.TypeName).Name),
                Construct(recordType, shape.Nodes, owner, columns, joins, select.Into)
            );
        }

        var members =
            select.Composition?.Members
            ?? new EquatableArray<CompositionMember>([
                .. select.Projection.Select(x =>
                {
                    var value = RowMember(rows, x);

                    return new CompositionMember(x.Name, value, value.Location);
                }),
            ]);

        if (members.Count == 0)
        {
            scope.Invalid(
                rows.Query!.Location,
                $"select the values of '{rows.Name}' that the result has, as '{{ {rows.Name}.id }}'"
            );

            return null;
        }

        var built = Built(recordType, select.Into?.TypeName);
        CheckNames(built, members, rows.Query!, rows.Entity);

        return Record(built, members, columns, joins);
    }

    // ShapeValidator has those of a shape, and QueryPlanner those of the record of the unit.
    private void CheckNames(
        BuiltType built,
        EquatableArray<CompositionMember> members,
        QueryBlockModel query,
        CatalogEntity row
    )
    {
        var isOfAnEntity = query.Select.Composition is null && !row.IsOfQueries;

        var problems = GeneratedName
            .Check(
                new GeneratedType(
                    built.RecordName,
                    $"a result member of query '{context.Query.Name}'"
                )
                {
                    IsOfTheUser = !built.IsRecord,
                },
                members.Select(x =>
                    SelectedMembers.Selected(x.Name, x.Location) with
                    {
                        IsOfAnEntity = isOfAnEntity,
                    }
                )
            )
            .ToList();

        if (problems.Count == 0)
        {
            return;
        }

        context.Diagnostics.AddRange(problems);

        // A query that a 'let' names is planned for each member that reads it.
        _refusedQueries.Add(query.Location);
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
        BuiltType built,
        EquatableArray<CompositionMember> members,
        IShapeColumns columns,
        List<SqlJoin> joins
    )
    {
        var declarations = new List<RecordMember>();
        var arguments = new List<ConstructionArgument>();
        var position = _records.Count;

        if (built.IsRecord)
        {
            _records.Add(null); // an outer record is declared before the ones it nests
        }

        foreach (var member in members)
        {
            var planned = member.Shape is { } shape
                ? PlanItemOnce(built.RecordName, shape, columns, joins)
                : Member(built.RecordName, member.Name, member.Value, columns, joins);

            if (planned is not var (type, read))
            {
                continue;
            }

            declarations.Add(new RecordMember(member.Name, type));
            arguments.Add(built.Argument(member.Name, read));
        }

        if (built.IsRecord)
        {
            _records[position] = new RecordPlan(built.RecordName, declarations);
        }

        return (new NamedResultType(built.Name), built.Construction(arguments));
    }

    private Construction Construct(
        string recordType,
        EquatableArray<ShapeNode> nodes,
        Owner owner,
        IShapeColumns columns,
        List<SqlJoin> joins,
        IntoTarget? into
    )
    {
        var built = Built(recordType, into?.TypeName);
        var members = new List<RecordMember>();
        var arguments = new List<ConstructionArgument>();
        var position = _records.Count;

        if (built.IsRecord)
        {
            _records.Add(null); // an outer record is declared before the ones it nests
        }

        foreach (var written in nodes)
        {
            var node = TableCollectionNodes.Expanded(written, owner.Entity.Model);

            if (node.Value is { } item && RefuseItemWithoutRow(item, owner))
            {
                continue;
            }

            var planned =
                node is { Value: { }, IsRef: true } ? PlanItemOnce(recordType, node, columns, joins)
                : node.Value is { } value ? Member(recordType, node.Name, value, columns, joins)
                : node.IsRef || IsReadValues(node, owner)
                    ? PlanReference(recordType, node, owner, columns, joins)
                : owner.Entity.Model.References.FirstOrDefault(x =>
                    x.Kind == ReferenceKind.Ref && x.Name == node.Name
                )
                    is { } keyRef
                    ? PlanReferenceKey(owner, keyRef, columns)
                : ComputedSelection.IsComputed(node, owner.Entity, RowMembers)
                    ? PlanComputed(node, owner, columns, joins)
                : PlanScalar(node, owner, columns);

            if (planned is not var (type, read))
            {
                continue;
            }

            members.Add(new RecordMember(node.Name, type));
            arguments.Add(built.Argument(node.Name, read));
        }

        if (built.IsRecord)
        {
            _records[position] = new RecordPlan(recordType, members);
        }

        return built.Construction(arguments);
    }

    // A computed member (106) of the row of a node, which no name of the unit is: it is read as of a row that is there, as
    // the members beside it are, since the whole record is missing with the row.
    private (ResultType Type, ResultValue Read)? PlanComputed(
        ShapeNode node,
        Owner owner,
        IShapeColumns columns,
        List<SqlJoin> joins
    )
    {
        var row = new RowSymbol(ReadValuesQuery.Hidden + owner.Alias, owner.Alias, owner.Entity);
        var outer = columns is ElementColumns ? scope.EnterNestedBlock(joins) : scope.Enter();
        scope.Use(scope.Capture().With(row));

        try
        {
            var name = ComputedSelection.ValueOf(row.Name, node.Name, node.Location);

            return new PredicateTranslator(scope).Read(name) is { } value
                ? ValueOf(value, columns, PresenceIn(owner, isNullable: false))
                : null;
        }
        finally
        {
            scope.Leave(outer);
        }
    }

    // 'map[key]' in a shape, with the map named as the member of the shape it is, which no value of a unit is read as.
    private bool RefuseItemWithoutRow(Expression value, Owner owner)
    {
        var found = value
            .DescendantsAndSelf()
            .OfType<ItemExpression>()
            .Select(x => (Item: x, Map: MapNamedAlone(x.Receiver, owner.Entity.Model)))
            .FirstOrDefault(x => x.Map is not null);

        if (found.Map is not { } map)
        {
            return false;
        }

        scope.Report(
            DiagnosticDescriptors.InvalidItemRead,
            found.Item.Location,
            ItemRefusals.WithoutItsRow(map, owner.Entity.Model.Name, owner.Path, owner.Collection)
        );

        return true;
    }

    // The map of the entity that a name alone stands for, where no 'let' or row of the unit has that name.
    private string? MapNamedAlone(Expression receiver, EntityModel entity)
    {
        if (receiver.Unwrapped is not NameExpression { Segments.Count: 1 } name)
        {
            return null;
        }

        var member = name.Segments[0].Text;
        var isNameOfTheUnit = scope.Let(member) is not null || scope.Row(member) is not null;

        return !isNameOfTheUnit && IsMap(entity, member) ? member : null;
    }

    // A map of entities, which is a collection of the entity, or one of values, which is a column of it.
    private static bool IsMap(EntityModel entity, string member) =>
        entity.References.Any(x => x.Name == member && x.Kind == ReferenceKind.Map)
        || entity.Properties.Any(x =>
            x.Name == member && ValueCollectionType.Of(x.DslType) is { IsMap: true }
        );

    private (ResultType Type, ResultValue Read) PlanScalar(
        ShapeNode node,
        Owner owner,
        IShapeColumns columns
    )
    {
        var property = owner.Entity.Model.Properties.First(x => x.Name == node.Name);

        return PlanValue(property, owner, columns);
    }

    // A name alone is a value of the row, or the collection of values that an entity holds for it.
    private static bool IsReadValues(ShapeNode node, Owner owner) =>
        owner.Entity.Model.StorageOf(node.Name) is { IsReadByRows: true };

    private (ResultType Type, ResultValue Read) PlanValue(
        PropertyModel property,
        Owner owner,
        IShapeColumns columns
    )
    {
        return (
            new NamedResultType(property.ClrType, property.IsNullable),
            columns.Read(
                owner.Key is { } key
                    ? HeldColumnOf(key, owner.Alias, property)
                    : ColumnOf(owner, property),
                property,
                PresenceIn(owner, property.IsNullable)
            )
        );
    }

    // A value that a row always has is still missing where the row is.
    private static ColumnPresence PresenceIn(Owner owner, bool isNullable) =>
        isNullable ? ColumnPresence.Optional
        : owner.MayBeAbsent ? ColumnPresence.WithItsOwner
        : ColumnPresence.Always;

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

        var path = owner.Path is null ? null : owner.Path + "." + reference.Name;

        return reference.Kind != ReferenceKind.Ref
            ? PlanCollection(
                type,
                node,
                Owned(owner, reference, target),
                SourceOf(target, SourceAlias.Of(node.Name, owner.Alias, owner.IsRoot)),
                columns,
                path
            )
            : PlanToOne(type, node, owner, reference, target, path, columns, joins);
    }

    private OwnedCollection Owned(Owner owner, ReferenceModel reference, CatalogEntity target)
    {
        var backlink = Backlinks.Of(target.Model, owner.Entity.Model, reference).Single();

        return new OwnedCollection(
            target,
            reference,
            backlink,
            owner.Alias,
            Entities.ColumnsOf(target, backlink, Convention)
        );
    }

    private (ResultType Type, ResultValue Read) PlanToOne(
        string type,
        ShapeNode node,
        Owner owner,
        ReferenceModel reference,
        CatalogEntity target,
        string? path,
        IShapeColumns columns,
        List<SqlJoin> joins
    )
    {
        var held = HeldBy(owner, reference);
        var readsRowAlone = held.Holds(node.Children, target, Entities);
        var joined = owner.Key is null ? scope.Following(owner.Row, reference) : null;
        var next = joined ?? owner.Row.Next(reference);

        var child = readsRowAlone
            ? owner with
            {
                Entity = target,
                Row = owner.Row with
                {
                    IsRoot = false,
                    MayBeAbsent = owner.Row.MayLackRowAfter(reference),
                },
                Path = path,
                Collection = null,
                Key = held,
            }
            : new Owner(target, next) { Path = path };

        if (!readsRowAlone && joined is null)
        {
            var join = ReferenceJoin.Create(
                Entities.ColumnsOf(owner.Entity, reference, Convention),
                owner.Alias,
                next.Alias,
                target.Model,
                target.DefaultSchema,
                next.MayBeAbsent,
                Convention
            );

            if (!scope.TryAddJoin(join, scope.JoinTargetDepth(owner.Alias), node.Location, joins))
            {
                context.IsUnreadable = true;
            }
        }

        var typeName = Built(type, node.Into?.TypeName).Name;

        if (reference.IsRequired)
        {
            return (
                new NamedResultType(typeName),
                Construct(type, node.Children, child, columns, joins, node.Into)
            );
        }

        var absences = readsRowAlone
            ? AbsencesInRow(held, child.Alias, columns)
            : [IsAbsentAsRow(target, held, child.Alias, columns)];

        var construct = Construct(type, node.Children, child, columns, joins, node.Into);

        return (
            new NamedResultType(typeName, IsNullable: true),
            absences
                .Reverse()
                .Aggregate(
                    (ResultValue)construct,
                    (value, isAbsent) => new PresentValue(isAbsent, value)
                )
        );
    }

    // The columns of the key that a reference points at, in the row of its owner or in the one that holds the owner's.
    private RowHeldKey HeldBy(Owner owner, ReferenceModel reference) =>
        owner.Key?.Under(reference.Name) ?? HeldBy(owner.Entity, reference);

    private RowHeldKey HeldBy(CatalogEntity row, ReferenceModel reference)
    {
        var columns = Entities.ColumnsOf(row, reference, Convention);

        return new RowHeldKey(row, columns)
        {
            Guards = reference.IsRequired ? [] : columns.GuardColumns(),
        };
    }

    // A reference that is not there has no value in its own columns, or in its optional shared columns when every part
    // is shared. One that has a value in some of them points at no row, which only a table without the check holds (027).
    private static IReadOnlyList<ResultValue> AbsencesInRow(
        RowHeldKey held,
        string alias,
        IShapeColumns columns
    ) =>
        [
            .. held
                .Columns.NullableColumns()
                .Select(x =>
                    columns.IsAbsent(
                        new ColumnExpr(alias, x.Column, x.Stored),
                        x.Stored.Value,
                        EntityKeyProperties.ClrType(x.DslType)
                    )
                ),
        ];

    // A row that is not there has no first column of its key, or of the referenced unique key when the target has none.
    private ResultValue IsAbsentAsRow(
        CatalogEntity target,
        RowHeldKey held,
        string alias,
        IShapeColumns columns
    )
    {
        var key = Entities.KeyOf(target, Convention).Columns;

        if (key.Count > 0)
        {
            var first = key[0];

            return columns.IsAbsent(
                new ColumnExpr(alias, first.Column, first.Stored),
                first.Stored.Value,
                EntityKeyProperties.ClrType(first.DslType)
            );
        }

        if (held.Columns.Count > 0)
        {
            var referenced = held.Columns[0];

            return columns.IsAbsent(
                new ColumnExpr(alias, referenced.Referenced, referenced.Stored),
                referenced.Stored.Value,
                EntityKeyProperties.ClrType(referenced.DslType)
            );
        }

        throw new System.InvalidOperationException(
            $"'{target.Model.Name}' has neither a primary key nor resolved reference columns to test row absence."
        );
    }

    private (ResultType Type, ResultValue Read) PlanCollection(
        string type,
        ShapeNode node,
        OwnedCollection owned,
        TableSource source,
        IShapeColumns columns,
        string? collectionPath = null
    )
    {
        var (target, reference) = (owned.Entity, owned.Reference);

        // What 'value:' names stands for each element, as a member written after ':' does.
        var single = reference.Storage is EntityMemberStorage values
            ? new EquatableArray<string>([values.Member])
            : node.Member;

        var isSingle = node.IsSingleMember || reference.Storage is not null;

        var elementColumns = new ElementColumns();
        var elementJoins = new List<SqlJoin>();

        var element = new Owner(
            target,
            new PathRow(source.Alias!, IsRoot: false, MayBeAbsent: false)
        )
        {
            Collection = collectionPath,
        };

        // One member stands for the element itself, so that there is no record.
        var (elementType, construct) = isSingle
            ? PlanMember(reference, single, element, elementColumns)
            : (
                new NamedResultType(Built(type, node.Into?.TypeName).Name),
                (ResultValue)Construct(
                    type,
                    node.Children,
                    element,
                    elementColumns,
                    elementJoins,
                    node.Into
                )
            );

        var belongsToOwner = owned.Correlation(source.Alias!);

        var key = KeyOf(reference, element, elementColumns);

        var comparer =
            reference.Kind == ReferenceKind.Set && !isSingle
                ? Comparer(type, node, reference, target)
                : null;

        var result = ResultTypeOf(reference.Kind, elementType, key?.ClrType);

        var order = new ListOrder(target, source.Alias!, Convention, Entities).OwnOrder(reference);

        // The value is the key of a set of values, which the database then gives once.
        var isDistinct = reference is { Kind: ReferenceKind.Set, Storage: not null };

        var rows = new SelectBlock(source, [.. elementColumns.Items])
        {
            Joins = [.. elementJoins],
            Where = [belongsToOwner],
            OrderBy = [.. order],
            IsOrderTotal = order.Count > 0,
            Distinct = isDistinct,
        };

        if (isDistinct)
        {
            context.CheckDistinct(rows);
        }

        var collection = new CollectionItem(rows, source.Alias!);

        _collectionDeclarations.Add(
            new CollectionReaderPlan(type, result, elementType, construct, elementColumns.Types)
            {
                Key = key?.Read,
                Comparer = comparer,
            }
        );

        return (result, columns.ReadCollection(collection, type));
    }

    // Declares what compares the elements of a Set by their key.
    private KeyComparerPlan Comparer(
        string record,
        ShapeNode node,
        ReferenceModel set,
        CatalogEntity element
    )
    {
        // The validator plans no Set whose key cannot be read.
        var comparer = new KeyComparerPlan(record, ElementKeyPath.Of(set, element, Entities)!)
        {
            UserType = node.Into is null ? null : Built(record, node.Into.TypeName).Name,
        };

        _collectionDeclarations.Add(comparer);

        return comparer;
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
        var member = MemberRead(reference, element, reference.Key!.Member);

        return (member.ClrType, columns.ReadKey(ColumnOf(element, member), member));
    }

    // A value member of the element, or the key that a reference of it holds.
    private (ResultType Type, ResultValue Read) PlanMember(
        ReferenceModel collection,
        EquatableArray<string> path,
        Owner element,
        ElementColumns columns
    )
    {
        var model = element.Entity.Model;
        var reference = model.References.FirstOrDefault(x => x.Name == path[0]);

        if (reference is null)
        {
            return PlanValue(MemberRead(collection, element, path[0]), element, columns);
        }

        var target = Entities.Target(element.Entity, reference)!;

        var key = EntityColumns.SingleKey(target.Model)! with
        {
            IsNullable = !reference.IsRequired,
        };

        var column = new ColumnExpr(
            element.Alias,
            EntityColumns.ForeignKeyColumn(reference, Convention),
            key.Stored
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

    // A member of the elements as the collection reads it. One of values that an entity holds is of the base that it is
    // declared with (047), whatever C# type the member has (045).
    private static PropertyModel MemberRead(ReferenceModel collection, Owner element, string name)
    {
        var member = element.Entity.Model.Properties.First(x => x.Name == name);

        return collection.Storage is null ? member : member.OfItsBase();
    }

    private ColumnExpr ColumnOf(Owner owner, PropertyModel property) =>
        Entities.ColumnOf(owner.Entity, property, owner.Alias, Convention);

    // A shared column holds a value whether the reference is there or not. It is selected as NULL without it, so that two
    // rows without the reference are one row of a distinct result.
    private SqlExpr HeldColumnOf(RowHeldKey key, string alias, PropertyModel property)
    {
        var held = key.Of(property);
        var column = Entities.ColumnOf(key.Row, held.Column, held.Stored, alias, Convention);

        return held.IsShared && key.Guards.Count > 0
            ? new GuardedExpr(
                new EquatableArray<SqlExpr>([
                    .. key.Guards.Select(g => (SqlExpr)new ColumnExpr(alias, g.Column, g.Stored)),
                ]),
                column
            )
            : column;
    }

    /// <summary>Reports <c>into</c> targets inside parenthesized queries that were never materialized into a shape.</summary>
    public static void ReportTargetsThatBuildNothing(PlanningContext context, ShapePlan? shape)
    {
        var planned = shape?.PlannedQueries ?? [];

        var unbuilt = context
            .Query.Body.Expressions.OfType<SubqueryExpression>()
            .Where(x => !planned.Contains(x.Query.Location))
            .SelectMany(x => x.Query.Select.Targets)
            .Select(x => x.Location)
            .Distinct();

        foreach (var location in unbuilt)
        {
            context.Report(DiagnosticDescriptors.IntoThatBuildsNothing, location);
        }
    }

    // Every type that a result builds passes here, that of a collection of a record as well as one written after 'into'.
    private BuiltType Built(string recordName, string? userType)
    {
        if (userType is not null)
        {
            Entities.ReachType(userType);
        }

        return new BuiltType(recordName, userType);
    }

    /// <summary>What a node builds: the record named after its place, or the type of its <c>into</c>.</summary>
    private sealed record BuiltType(string RecordName, string? UserType)
    {
        public bool IsRecord => UserType is null;

        public string Name => UserType is null ? RecordName : "global::" + UserType;

        // A generated record declares its members in the order of the arguments; a user's type may not.
        public ConstructionArgument Argument(string member, ResultValue value) =>
            new(IsRecord ? null : member, value);

        public Construction Construction(IReadOnlyList<ConstructionArgument> arguments) =>
            new(UserType ?? RecordName, !IsRecord, arguments);
    }

    /// <summary>The entity a level of the shape reads from, under its alias.</summary>
    private sealed record Owner(CatalogEntity Entity, PathRow Row)
    {
        public string Alias => Row.Alias;

        public bool IsRoot => Row.IsRoot;

        public bool MayBeAbsent => Row.MayBeAbsent;

        /// <summary>How the unit writes the row, as <c>c.main</c>; null where it has no way to.</summary>
        public string? Path { get; init; }

        /// <summary>The collection that the row is an element of, as <c>c.venues</c>, where a nested shape lists it.</summary>
        public string? Collection { get; init; }

        /// <summary>
        /// Where the entity is not joined: what the row under <see cref="Alias"/> holds of its key.
        /// </summary>
        public RowHeldKey? Key { get; init; }
    }
}
