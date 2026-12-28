using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Reads collections and queries in parentheses, and aggregates them (026).</summary>
internal sealed class CollectionPlanner(UnitScope scope, PlanningContext context)
{
    private const string RowsName = "__rows";
    private const string ValueName = "__v";

    /// <summary>How many queries were written so far, which tells whether a part of the statement reads one.</summary>
    public int Count { get; private set; }

    /// <summary>Reports what is wrong with a collection that nothing reads.</summary>
    public void Check(Expression collection)
    {
        if (Open(collection, rowName: null) is { } opened)
        {
            CheckSelected(opened);
            scope.Leave(opened.Outer);
        }
    }

    /// <summary>
    /// Plans the rows of a collection and leaves its names in scope, for its select list to be translated;
    /// <see cref="UnitScope.Leave"/> ends it. Null after reporting why there are no rows.
    /// </summary>
    /// <param name="collection">The collection.</param>
    /// <param name="rowName">The name of a row, where the collection is a path, which declares none.</param>
    public CollectionRows? Open(Expression collection, string? rowName)
    {
        var (written, named) = Definition(collection, scope.Let, among: null);
        var site = scope.Capture();
        var outer = scope.Enter();

        // A named collection is read with the names it was named among, whatever is declared where it is used.
        if (named is { } names)
        {
            scope.Use(names);
        }

        // A collection of values that an entity holds is read as the query of its values.
        if (
            written is NameExpression path
            && scope.ReferenceOf(path) is { Storage: EntityMemberStorage values } read
        )
        {
            written = ReadValuesQuery.Of(path, read, values.Member);
        }

        var query = written is SubqueryExpression subquery ? subquery.Query : null;

        var segments = written switch
        {
            SubqueryExpression x => x.Query.SourceSegments,
            NameExpression x => x.Segments,
            _ => default,
        };

        var name = query?.Alias ?? rowName ?? "__element";

        var owned = segments.Count > 1 ? Owned(segments) : null;

        var entity =
            segments.Count > 1
                ? owned?.Entity
                : context.Entity(segments[0].Text, segments[0].Location);

        if (entity is null || IsQueryOfReadValues(query, owned))
        {
            scope.Leave(outer);
            return null;
        }

        if (query is not null && owned?.Reference.Place == CollectionStorage.Table)
        {
            Refuse(
                collection,
                $"'{segments[segments.Count - 1].Text}' has a table of its own, and is no source of a query; ask it with 'Any', 'All', 'Count', 'Contains' or 'ContainsKey'"
            );

            scope.Leave(outer);

            return null;
        }

        var joins = scope.Joins;
        var alias = context.Alias(name, scope.Aliases);
        var isWritten = name[0] != ReadValuesQuery.Hidden;

        scope.Declare(
            new RowSymbol(name, alias, entity) { Declaration = isWritten ? query?.Location : null }
        );

        var stages = new QueryStages();

        if (owned is not null)
        {
            stages.Current.Where.Add(owned.Correlation(alias));

            // The elements of a List come in its order (030), which the keys of the query go before.
            stages.SourceOrder = new ListOrder(
                entity,
                alias,
                context.Convention,
                context.Entities
            ).OwnOrder(owned.Reference);
        }

        if (query is not null)
        {
            var uses = LetUses.Of([.. query.Clauses], query.Select.Expressions);

            new ClausePlanner(scope, context, stages, uses)
            {
                Row = new RowSymbol(name, alias, entity),
            }.Read(query.Clauses);

            // What it selects has no 'when', and is not always read: a count reads none of it. In a unit with a 'from',
            // what holds the parentheses is checked with all that they hold (WhereClauses).
            if (scope.Unit.WithoutFrom)
            {
                foreach (var selected in query.Select.Expressions)
                {
                    WhereClauses.RefuseOptional(
                        selected,
                        "select",
                        scope,
                        context.Query.DeclaredParameters
                    );
                }
            }
        }

        scope.Joins = joins;
        Count++;

        var table = new TableSource(
            EntityTables.Of(entity.Model, entity.DefaultSchema, context.Convention),
            alias
        );

        return new CollectionRows(outer, site, query, stages, table, entity, name, alias);
    }

    // A collection of values has no rows of its own that a query in parentheses could read members of.
    private bool IsQueryOfReadValues(QueryBlockModel? query, OwnedCollection? owned)
    {
        if (
            owned?.Reference.Storage is null
            || query is null
            || query.Alias[0] == ReadValuesQuery.Hidden
        )
        {
            return false;
        }

        scope.Report(
            DiagnosticDescriptors.InvalidCollectionUse,
            query.Location,
            $"'{owned.Reference.Name}' is a collection of values; a query in parentheses is not read from it"
        );

        return true;
    }

    /// <summary>
    /// <c>Contains</c> and <c>ContainsKey</c> of a collection of values that an entity holds (047), which ask whether
    /// some element has the value, or the key.
    /// </summary>
    public Operand? Search(CallExpression call)
    {
        var reference = scope.ReferenceOf(call.Receiver)!;
        var isMap = reference.Kind == ReferenceKind.Map;

        if (call.Method == "ContainsKey" != isMap)
        {
            return Refuse(
                call,
                isMap
                    ? "a Map is searched by its keys, with 'ContainsKey'"
                    : $"'ContainsKey' is a method of a Map, not of a {reference.Kind}"
            );
        }

        if (call.Arguments.Count != 1)
        {
            return Refuse(call, $"'{call.Method}' takes one argument");
        }

        // The keys are asked of a member of the element, which a map that cannot be read may not have.
        var rows =
            !isMap ? call.Receiver
            : Owned(call.Receiver) is null ? null
            : KeysOf(call.Receiver, reference);

        if (rows is null)
        {
            return null;
        }

        var sought = ReadValuesQuery.Hidden + "sought";

        var row = new NameExpression(
            new EquatableArray<NameSegment>([new NameSegment(sought, call.Location)]),
            call.Location
        );

        var condition = new ComparisonExpression(
            row,
            ComparisonOperator.Equal,
            call.Arguments[0],
            call.Arguments[0].Location
        );

        return Aggregate(
            new CallExpression(
                rows,
                "Any",
                new EquatableArray<Expression>([
                    new LambdaExpression(sought, condition, call.Location),
                ]),
                call.Location
            )
        );
    }

    // The keys of a map that is read from an entity, as a query of them.
    private SubqueryExpression? KeysOf(Expression collection, ReferenceModel map)
    {
        var (written, _) = Definition(collection, scope.Let, among: null);

        return written is NameExpression path
            ? ReadValuesQuery.Of(path, map, map.Key!.Member)
            : null;
    }

    // The path or query behind an expression, and for a 'let' of one the names it was named among.
    private (Expression Written, VisibleNames? Among) Definition(
        Expression expression,
        System.Func<string, LetSymbol?> let,
        VisibleNames? among
    )
    {
        var written = expression.Unwrapped;

        if (NamedCollection(written, let) is not { Among: { } names } named)
        {
            return (written, among);
        }

        var used = ((NameExpression)written).Segments[0];
        context.Names?.Add(used.Location, used.Text, NameKind.Let, named.Declaration);

        return Definition(named.Collection!, names.Let, names);
    }

    private static LetSymbol? NamedCollection(
        Expression written,
        System.Func<string, LetSymbol?> let
    ) =>
        written is NameExpression { Segments.Count: 1 } name
        && let(name.Segments[0].Text) is { Collection: not null } found
            ? found
            : null;

    /// <inheritdoc cref="ItemPlanner.Read"/>
    public Operand? Item(ItemExpression item, System.Func<RowSymbol, Operand?> read) =>
        new ItemPlanner(scope, context, this).Read(item, read);

    /// <inheritdoc cref="ItemPlanner.Row"/>
    public RowSymbol? ItemRow(ItemExpression item) =>
        new ItemPlanner(scope, context, this).Row(item);

    public Operand? Aggregate(CallExpression call)
    {
        var lambda = call.Arguments.Count == 1 ? call.Arguments[0] as LambdaExpression : null;

        if (call.Arguments.Count > 0 && lambda is null)
        {
            return Refuse(call, $"'{call.Method}' takes a lambda, as in 'x => x.total'");
        }

        if (call.Method == "All" && lambda is null)
        {
            return Refuse(call, "'All' takes the condition its rows are asked about");
        }

        var errorsBefore = context.Errors;

        if (Open(call.Receiver, lambda?.Parameter) is not { } rows)
        {
            return null;
        }

        var collectionJoins = scope.Joins;

        try
        {
            var operand = call.Method switch
            {
                "Any" => Exists(call, rows, lambda, negated: false),
                "All" => Exists(call, rows, lambda, negated: true),
                "Count" => CountRows(call, rows, lambda),
                _ => Summary(call, rows, lambda),
            };

            return context.Errors > errorsBefore ? null : operand;
        }
        finally
        {
            scope.Leave(rows.Outer);
            scope.Joins = collectionJoins;
        }
    }

    private Operand? Exists(
        CallExpression call,
        CollectionRows rows,
        LambdaExpression? lambda,
        bool negated
    )
    {
        // Which values a page has depends on their being told apart, so it is made of the values first.
        if (rows.IsDistinct && rows.Stages.Current.IsPaged)
        {
            return ExistsValue(call, rows, lambda);
        }

        CheckSelected(rows);
        Filter(rows, lambda, negated);

        var block = rows.Stages.Assemble(
            rows.Table,
            rows.Alias,
            new Selection([new ExpressionItem(new OneExpr(GoodbType.Int))], [], [])
        );

        return new Operand(new ExistsBlockExpr(Unordered(block), negated), GoodbType.Bool);
    }

    private Operand? ExistsValue(CallExpression call, CollectionRows rows, LambdaExpression? lambda)
    {
        if (lambda is not null)
        {
            return RefuseConditionOnDistinct(call);
        }

        if (Selected(call, rows) is not { } selected)
        {
            return null;
        }

        var block = Over(rows, selected, [], new OneExpr(GoodbType.Int));

        return new Operand(new ExistsBlockExpr(block, Negated: false), GoodbType.Bool);
    }

    private Operand? CountRows(CallExpression call, CollectionRows rows, LambdaExpression? lambda)
    {
        var selected = rows.IsDistinct ? Selected(call, rows) : null;

        // The condition on a value that is told apart can be asked of each element, which has that value.
        if (rows.IsDistinct && lambda is not null && !rows.ReadsValues)
        {
            return RefuseConditionOnDistinct(call);
        }

        if (!rows.IsDistinct)
        {
            CheckSelected(rows);
        }

        Filter(rows, lambda, negated: false);

        var count = new AggregateExpr(AggregateFunction.Count, null, GoodbType.Int, GoodbType.Int);

        var block =
            rows.Stages.Current.IsPaged || rows.IsDistinct
                ? Over(
                    rows,
                    selected ?? [new ExpressionItem(new OneExpr(GoodbType.Int))],
                    [],
                    count
                )
                : Unordered(
                    rows.Stages.Assemble(
                        rows.Table,
                        rows.Alias,
                        new Selection([new ExpressionItem(count)], [], [])
                    )
                );

        return new Operand(new ScalarExpr(block), GoodbType.Int);
    }

    // The condition of a lambda, which applies to the rows of a page where there is one.
    private void Filter(CollectionRows rows, LambdaExpression? lambda, bool negated)
    {
        if (lambda is null)
        {
            return;
        }

        if (rows.Stages.Current.IsPaged)
        {
            rows.Stages.Close();
        }

        scope.Joins = rows.Stages.Current.FilterJoins;
        Bind(lambda, rows);

        if (new PredicateTranslator(scope).Condition(lambda.Body) is { } condition)
        {
            rows.Stages.Current.Where.Add(negated ? new NotTrueExpr(condition) : condition);
        }
    }

    // The name a lambda gives to a row, or to the value of a query that selects one. The value is read among the
    // names of the collection, and the body of the lambda among those around the call.
    private void Bind(LambdaExpression lambda, CollectionRows rows)
    {
        var value = rows.Entity.Model is { CollectionOwner: null } or { Record: not null }
            ? SelectedValue(lambda, rows.Query?.Select)
            : ValueOfItem(rows);

        scope.Use(rows.Site);

        if (value is not null)
        {
            scope.Declare(
                lambda.Parameter,
                value with
                {
                    Declaration = lambda.Location,
                    IsLambda = true,
                }
            );
        }
        else
        {
            scope.Declare(
                new RowSymbol(lambda.Parameter, rows.Alias, rows.Entity)
                {
                    Declaration = lambda.Location,
                    IsLambda = true,
                }
            );
        }
    }

    // The one value of a row of the table of a collection of values.
    private LetSymbol ValueOfItem(CollectionRows rows)
    {
        var property = rows.Entity.Model.Properties.First(x => x.Name == CollectionTables.Value);

        return new LetSymbol(
            new Operand(ColumnOf(rows, property), GoodbType.From(property.DslType)),
            null,
            ReadsRow: true
        );
    }

    private ColumnExpr ColumnOf(CollectionRows rows, PropertyModel property) =>
        new(rows.Alias, EntityColumns.ValueColumn(property, context.Convention), property.Stored);

    /// <summary>
    /// Whether a collection with a table holds a value, or a <c>Map</c> a key: whether there is a row of it for this
    /// owner with that value or key.
    /// </summary>
    public Operand? Holds(CallExpression call, string member, ValueCollectionSearch search)
    {
        var column = member == CollectionTables.Key ? CollectionTables.Key : CollectionTables.Value;
        var errorsBefore = context.Errors;

        if (Open(call.Receiver, rowName: null) is not { } rows)
        {
            return null;
        }

        try
        {
            if (rows.Entity.Model.Record is { } item && column == CollectionTables.Value)
            {
                return HoldsItem(call, rows, item);
            }

            var property = rows.Entity.Model.Properties.First(x => x.Name == column);
            var type = GoodbType.From(property.DslType);

            // The value that is sought is read among the names around the call, not among those of the rows.
            var names = scope.Capture();
            scope.Use(rows.Site);
            var sought = search.Sought(call, type);
            scope.Use(names);

            if (sought is null || context.Errors > errorsBefore)
            {
                return null;
            }

            rows.Stages.Current.Where.Add(
                new ComparisonExpr(
                    ColumnOf(rows, property),
                    ComparisonOperator.Equal,
                    sought.Sql,
                    type
                )
            );

            return HasRows(rows);
        }
        finally
        {
            scope.Leave(rows.Outer);
        }
    }

    // Whether there is a row whose members are all those of the item that a parameter holds, NULL being equal to NULL.
    // It is the record that says which record the parameter is of, as in a write.
    private Operand? HoldsItem(CallExpression call, CollectionRows rows, string item)
    {
        if (
            call.Arguments.Count != 1
            || call.Arguments[0] is not ParameterExpression written
            || context.Query.DeclaredParameters.FirstOrDefault(x => x.Name == written.Name)
                is not { IsList: false, IsOptional: false, MayBeMissing: false } parameter
            || parameter.ClrType != $"global::{rows.Entity.Model.ItemRecord}"
        )
        {
            scope.Invalid(
                call.Location,
                $"'{call.Written}' looks for a parameter of type '{item}'"
            );

            return null;
        }

        if (rows.Entity.Model.Properties.Any(x => !GoodbType.From(x.DslType).IsComparable))
        {
            scope.Invalid(
                call.Location,
                $"'{call.Written}' compares every member of an item, and a 'JsonText' member is not compared"
            );

            return null;
        }

        foreach (var property in CollectionTables.ItemMembers(rows.Entity.Model))
        {
            var type = GoodbType.From(property.DslType);
            var column = ColumnOf(rows, property);

            var member = new ParameterInput(
                parameter.Name,
                ReadsValue: false,
                ConvertedValue.Of(property.CSharp, property.IsNullable),
                new ReferenceKeyPart(Naming.ToPascalCase(property.Name))
                {
                    CSharp = property.CSharp,
                }
            );

            var sought = new ParamExpr(scope.Add(member, type), type);
            var equal = new ComparisonExpr(column, ComparisonOperator.Equal, sought, type);

            rows.Stages.Current.Where.Add(
                property.IsNullable
                    ? new GroupExpr(
                        new LogicalExpr(
                            LogicalOperator.Or,
                            new LogicalExpr(
                                LogicalOperator.And,
                                new IsNullExpr(column, Negated: false),
                                new IsNullExpr(sought, Negated: false)
                            ),
                            equal
                        )
                    )
                    : equal
            );
        }

        return HasRows(rows);
    }

    private static Operand HasRows(CollectionRows rows)
    {
        var block = rows.Stages.Assemble(
            rows.Table,
            rows.Alias,
            new Selection([new ExpressionItem(new OneExpr(GoodbType.Int))], [], [])
        );

        return new Operand(new ExistsBlockExpr(Unordered(block), Negated: false), GoodbType.Bool);
    }

    // What the lambda's parameter stands for, where the rows are one value each; null where it is a row.
    private LetSymbol? SelectedValue(LambdaExpression lambda, SelectModel? select)
    {
        if (select?.Value is { } value)
        {
            var operand = new PredicateTranslator(scope).Read(value);
            var held = operand is null ? null : operand with { Sql = new GroupExpr(operand.Sql) };

            return new LetSymbol(held, null, ReadsRow: true);
        }

        if (
            select is not null
            && (
                select.Composition is not null
                || select.Shape is not null
                || select.Projection.Count > 0
            )
        )
        {
            scope.Invalid(
                lambda.Location,
                "a lambda reads the rows of a query that selects them or one value of them"
            );
        }

        return null;
    }

    // A count and a test read nothing of what a query selects, which is checked all the same.
    private void CheckSelected(CollectionRows rows)
    {
        if (rows.Query is not { } query)
        {
            return;
        }

        var select = query.Select;

        foreach (var field in select.Projection)
        {
            if (rows.Entity.Model.Properties.All(x => x.Name != field.Name))
            {
                context.Report(
                    DiagnosticDescriptors.UnknownQueryColumn,
                    field.Location,
                    field.Name,
                    rows.Entity.Model.Name
                );
            }
        }

        if (select.Shape is { } shape)
        {
            new ShapeValidator(
                context.Query.Name,
                context.Entities,
                context.Diagnostics,
                context.Names
            ).Validate(shape.Nodes, rows.Entity, recordType: null, isElement: true);
        }

        var values = select.Value is { } one
            ? [one]
            : select.Composition?.Members.Select(x => x.Value).ToList() ?? [];

        var bound = scope.BindCount;
        var joins = scope.Joins;
        scope.Joins = [];
        var translator = new PredicateTranslator(scope);

        // An item of entities that is selected whole is no value to check.
        foreach (var value in values.Where(x => !scope.IsWholeItem(x)))
        {
            translator.Read(value);
        }

        scope.Forget(bound);
        scope.Joins = joins;
    }

    private Operand? Summary(CallExpression call, CollectionRows rows, LambdaExpression? lambda)
    {
        var joins = new List<SqlJoin>();
        scope.Joins = joins;

        // Values of an entity are told apart first and then given to the lambda, which only reads the value.
        if (lambda is not null && rows.IsDistinct && !rows.ReadsValues)
        {
            return Refuse(call, $"'{call.Method}' of distinct values takes no lambda");
        }

        if (lambda is null && rows.Query?.Select.Value is null)
        {
            return Refuse(
                call,
                $"'{call.Method}' takes a lambda where the rows are not one value each"
            );
        }

        // Before the lambda is bound, which hides the names that the values are selected with.
        var told = rows.IsDistinct && lambda is not null ? Selected(call, rows) : null;
        scope.Joins = joins;
        var value = Summed(rows, lambda);

        if (value is null || TypeOf(call, value.Type) is not { } type)
        {
            return null;
        }

        var function = call.Method switch
        {
            "Sum" => AggregateFunction.Sum,
            "Average" => AggregateFunction.Average,
            "Min" => AggregateFunction.Min,
            "Max" => AggregateFunction.Max,
            _ => throw new System.NotSupportedException($"Unknown aggregate: {call.Method}"),
        };

        var sql = PredicateTranslator.Output(value);
        var block = Aggregated(rows, joins, function, sql, value.Type, type, told);

        return new Operand(new ScalarExpr(block), type)
        {
            Absence = call.Method == "Sum" ? Absence.None : value.Absence | Absence.Possible,
            // The greatest and the least are values of those compared, and keep their C# type (045); those that an
            // entity holds for a collection are of the base that it is declared with.
            Converted = call.Method is "Min" or "Max" && !rows.ReadsValues ? value.CSharp : null,
        };
    }

    // What a sum and its like are made of: the body of the lambda, or else the value the query selects.
    private Operand? Summed(CollectionRows rows, LambdaExpression? lambda)
    {
        if (lambda is null)
        {
            return new PredicateTranslator(scope).Read(rows.Query!.Select.Value!);
        }

        Bind(lambda, rows);
        return new PredicateTranslator(scope).Read(lambda.Body);
    }

    private SelectBlock Aggregated(
        CollectionRows rows,
        IReadOnlyList<SqlJoin> joins,
        AggregateFunction function,
        SqlExpr value,
        GoodbType valueType,
        GoodbType type,
        IReadOnlyList<SqlSelectItem>? told
    )
    {
        var item = new ExpressionItem(value) { ValueType = valueType };

        if (!rows.Stages.Current.IsPaged && !rows.IsDistinct)
        {
            var direct = Unordered(
                rows.Stages.Assemble(
                    rows.Table,
                    rows.Alias,
                    new Selection(
                        [new ExpressionItem(new AggregateExpr(function, value, valueType, type))],
                        joins,
                        []
                    )
                )
            );

            // SQL takes an aggregate that reads nothing of its own rows for one of the statement around it.
            var own = new HashSet<string>(BlockSealer.Defines(direct));

            if (SqlRewriter.Reads(value).Any(own.Contains))
            {
                return direct;
            }
        }

        var column = new ColumnExpr(RowsName, ValueName, StoredColumn.TypeOf(value, valueType));

        return Over(
            rows,
            [.. told ?? [], item with { Alias = ValueName }],
            joins,
            new AggregateExpr(function, column, valueType, type)
        );
    }

    // What is read of the values the rows are made of first.
    private SelectBlock Over(
        CollectionRows rows,
        IReadOnlyList<SqlSelectItem> items,
        IReadOnlyList<SqlJoin> joins,
        SqlExpr read
    )
    {
        var values = rows.Stages.Assemble(
            rows.Table,
            rows.Alias,
            new Selection(items, joins, []) { Distinct = rows.IsDistinct }
        );

        var source = rows.Stages.Current.IsPaged ? values : Unordered(values);

        context.CheckDistinct(source);

        return new SelectBlock(new BlockSource(source, RowsName), [new ExpressionItem(read)]);
    }

    private Operand? RefuseConditionOnDistinct(CallExpression call) =>
        Refuse(
            call,
            "a condition on distinct rows is written as a 'where' of the query in parentheses"
        );

    // What a distinct query selects, which is what is told apart.
    private List<SqlSelectItem>? Selected(CallExpression call, CollectionRows rows)
    {
        var select = rows.Query!.Select;
        var translator = new PredicateTranslator(scope);

        if (select.Shape is { } shape && !CanBeRead(shape, rows))
        {
            return null;
        }

        var values = SelectedValues(rows, select);

        if (values.Count == 0)
        {
            Refuse(call, "distinct rows are told apart by the values they select");

            return null;
        }

        var joins = new List<SqlJoin>();
        scope.Joins = joins;
        var items = new List<SqlSelectItem>();

        foreach (var value in values)
        {
            if (translator.Read(value) is { } operand)
            {
                items.Add(
                    new ExpressionItem(PredicateTranslator.Output(operand), ValueName + items.Count)
                    {
                        ValueType = operand.Type,
                    }
                );
            }
        }

        rows.Stages.Current.FilterJoins.AddRange(joins);

        return items;
    }

    // A value alone, the values of a composition, what a shape reads, or the members a projection names.
    private List<Expression> SelectedValues(CollectionRows rows, SelectModel select)
    {
        if (select.Value is { } one)
        {
            return [one];
        }

        if (select.Composition is { } composition)
        {
            return [.. composition.Members.Select(x => x.Value)];
        }

        return select.Shape is { } shape
            ? ShapeValues(shape.Nodes, rows.Entity, [Segment(rows.Name, rows.Query!.Location)])
            : [.. select.Projection.Select(x => ShapePlanner.RowMember(rows, x))];
    }

    // The values the elements of a list of this shape are made of, so that both tell apart the same rows.
    private List<Expression> ShapeValues(
        EquatableArray<ShapeNode> nodes,
        CatalogEntity entity,
        List<NameSegment> path
    )
    {
        var values = new List<Expression>();

        foreach (var written in nodes)
        {
            var node = TableCollectionNodes.Expanded(written, entity.Model);

            if (node.Value is { } computed)
            {
                values.Add(computed);
                continue;
            }

            List<NameSegment> member = [.. path, Segment(node.Name, node.Location)];

            if (!node.IsRef)
            {
                values.Add(Name(member, node.Location));
                continue;
            }

            var reference = entity.Model.References.First(x => x.Name == node.Name);
            var target = context.Entities.Target(entity, reference)!;

            // Its key tells a row that is absent from one whose values are all null.
            if (!reference.IsRequired)
            {
                // The first value of the key tells it, however far into the key it is.
                var key = context.Entities.KeyOf(target, context.Convention).Columns[0];

                values.Add(
                    Name(
                        [.. member, .. key.Path.Select(x => Segment(x, node.Location))],
                        node.Location
                    )
                );
            }

            values.AddRange(ShapeValues(node.Children, target, member));
        }

        return values;
    }

    private static NameSegment Segment(string text, LocationInfo location) => new(text, location);

    private static NameExpression Name(List<NameSegment> path, LocationInfo location) =>
        new(new EquatableArray<NameSegment>([.. path]), location);

    private bool CanBeRead(SelectShape shape, CollectionRows rows)
    {
        var isValid = new ShapeValidator(
            context.Query.Name,
            context.Entities,
            context.Diagnostics,
            context.Names
        ).Validate(shape.Nodes, rows.Entity, recordType: null, isElement: true);

        // Also where the schema is what is wrong, and nothing was reported here.
        context.IsUnreadable |= !isValid;

        return isValid;
    }

    // The type C# gives the result, or null after reporting that the values have none.
    private GoodbType? TypeOf(CallExpression call, GoodbType value)
    {
        var isSupported = call.Method is "Sum" or "Average"
            ? value.IsNumeric
            : value.IsNumeric || value.IsText || value.IsTemporal;

        if (!isSupported)
        {
            Refuse(call, $"'{call.Method}' does not take values of type {value}");

            return null;
        }

        return call.Method switch
        {
            "Sum" when value.Name is "Byte" or "Short" => GoodbType.Int,
            "Average" when value.IsInteger => GoodbType.Double,
            _ => value,
        };
    }

    // The order of rows that are not paged says nothing to what asks about all of them.
    private static SelectBlock Unordered(SelectBlock block) =>
        block.Take is null && block.Skip is null ? block with { OrderBy = [] } : block;

    private Operand? Refuse(Expression expression, string message)
    {
        scope.Report(DiagnosticDescriptors.InvalidCollectionUse, expression.Location, message);

        return null;
    }

    /// <summary>
    /// The collection of a row that an expression names, by its path or by a <c>let</c> of it, with the joins that lead
    /// to the row; or null after reporting why it names none.
    /// </summary>
    public OwnedCollection? Owned(Expression collection)
    {
        var (written, named) = Definition(collection, scope.Let, among: null);

        if (written is not NameExpression { Segments.Count: > 1 } path)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidItemRead,
                collection.Location,
                ItemRefusals.NotAMap
            );

            return null;
        }

        var outer = scope.Enter();

        try
        {
            if (named is { } names)
            {
                scope.Use(names);
            }

            return Owned(path.Segments);
        }
        finally
        {
            scope.Leave(outer);
        }
    }

    // The collection of a row, as 'c.orders': the elements that refer to the row the path leads to.
    private OwnedCollection? Owned(EquatableArray<NameSegment> segments)
    {
        var first = segments[0];

        if (scope.Row(first.Text) is not { } row)
        {
            scope.Report(
                DiagnosticDescriptors.UndeclaredAlias,
                first.Location,
                first.Text,
                string.Empty
            );

            return null;
        }

        scope.Say(first, row);

        if (!scope.CheckConditionalAccess(segments, row))
        {
            return null;
        }

        var owner = row.Entity;
        var alias = row.SqlAlias;
        var mayBeAbsent = row.IsOptional;

        for (var i = 1; i < segments.Count; i++)
        {
            var segment = segments[i];

            var reference = owner.Model.References.FirstOrDefault(x => x.Name == segment.Text);

            if (reference is null || context.Entities.Target(owner, reference) is not { } target)
            {
                context.Report(
                    DiagnosticDescriptors.UnknownQueryColumn,
                    segment.Location,
                    segment.Text,
                    owner.Model.Name
                );

                return null;
            }

            context.Names?.Add(
                segment.Location,
                segment.Text,
                reference.DeclaredAt is null ? NameKind.BuiltinMember : NameKind.Member,
                reference.DeclaredAt
            );

            var isLast = i == segments.Count - 1;

            if (isLast == (reference.Kind == ReferenceKind.Ref))
            {
                scope.Report(
                    DiagnosticDescriptors.InvalidCollectionUse,
                    segment.Location,
                    isLast
                        ? $"'{segment.Text}' is one row, not a collection"
                        : $"'{segment.Text}' is a collection; only the last part of a path is one"
                );

                return null;
            }

            if (isLast)
            {
                return Elements(reference, segment, owner, alias, target);
            }

            mayBeAbsent |= !reference.IsRequired;
            var next = SourceAlias.Of(
                segment.Text,
                alias,
                isRoot: row.IsRoot && alias == row.SqlAlias
            );

            if (!EntityColumns.HasIdentity(target.Model))
            {
                context.Report(
                    DiagnosticDescriptors.JoinWithoutSingleKey,
                    segment.Location,
                    segment.Text,
                    target.Model.Name
                );

                return null;
            }

            if (scope.Joins.All(x => x.Target.Alias != next))
            {
                scope.Joins.Add(
                    ReferenceJoin.Create(
                        context.Entities.ColumnsOf(owner, reference, context.Convention),
                        alias,
                        next,
                        target.Model,
                        target.DefaultSchema,
                        mayBeAbsent,
                        context.Convention
                    )
                );
            }

            owner = target;
            alias = next;
        }

        return null;
    }

    private OwnedCollection? Elements(
        ReferenceModel collection,
        NameSegment segment,
        CatalogEntity owner,
        string ownerAlias,
        CatalogEntity target
    )
    {
        // A refused List or Map is reported with the schema.
        if (
            !CollectionRules.CanBeRead(
                collection,
                target.Model,
                x => context.Entities.Target(target, x) is not null,
                x => context.Entities.ColumnsOf(target, x, context.Convention)
            )
        )
        {
            context.IsUnreadable = true;

            return null;
        }

        if (!EntityColumns.HasIdentity(owner.Model))
        {
            context.Report(
                DiagnosticDescriptors.JoinWithoutSingleKey,
                segment.Location,
                segment.Text,
                owner.Model.Name
            );

            return null;
        }

        var backlinks = Backlinks.Of(target.Model, owner.Model, collection);

        if (backlinks.Count == 1)
        {
            return new OwnedCollection(
                target,
                collection,
                backlinks[0],
                ownerAlias,
                context.Entities.ColumnsOf(target, backlinks[0], context.Convention)
            );
        }

        // An 'owner:' that names nothing, or was not read, is reported with the schema.
        if (backlinks.Count == 0 ? collection.Owner is not null : collection.IsOptionRefused)
        {
            context.IsUnreadable = true;

            return null;
        }

        if (backlinks.Count == 0)
        {
            context.Report(
                DiagnosticDescriptors.CollectionWithoutBacklink,
                segment.Location,
                segment.Text,
                target.Model.Name,
                owner.Model.Name
            );
        }
        else
        {
            context.Report(
                DiagnosticDescriptors.AmbiguousCollectionBacklink,
                segment.Location,
                segment.Text,
                target.Model.Name,
                owner.Model.Name,
                string.Join(", ", backlinks.Select(x => x.Name)),
                backlinks[0].Name
            );
        }

        return null;
    }
}
