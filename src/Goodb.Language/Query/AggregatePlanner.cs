using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Translates aggregate function calls (<c>count</c>, <c>any</c>, <c>all</c>, <c>sum</c>, <c>average</c>, <c>min</c>,
/// <c>max</c>) over collections and inline queries into SQL expressions (087).
/// </summary>
internal sealed class AggregatePlanner(
    UnitScope scope,
    PlanningContext context,
    CollectionPlanner collections
)
{
    private const string RowsName = "__rows";
    private const string ValueName = "__v";

    private readonly GroupAggregatePlanner _groupAggregates = new(scope, context);
    private readonly EachFormPlanner _eachForms = new(scope, context);
    private readonly CollectionPathCheck _paths = new(scope, context);

    /// <summary>Plans <paramref name="call"/>, or returns <see langword="null"/> after reporting why it fails.</summary>
    public Operand? Read(AggregateCallExpression call) =>
        _eachForms.Read(call) is { } read ? ReadArgument(read) : null;

    private Operand? ReadArgument(AggregateCallExpression call)
    {
        if (call.Argument.Unwrapped is SubqueryExpression { Query.LetsBefore.Count: > 0 } outside)
        {
            return ReadAfterLets(call, outside);
        }

        if (_groupAggregates.TryRead(call) is { Handled: true } grouped)
        {
            return grouped.Value;
        }

        if (!scope.IsCollection(call.Argument))
        {
            return RefuseNonCollection(call);
        }

        var errorsBefore = context.Errors;

        if (Open(call.Argument) is not { } aggregateRows)
        {
            return null;
        }

        try
        {
            var operand = call.Kind switch
            {
                AggregateKind.Any => Exists(call, aggregateRows),
                AggregateKind.All => AllMatch(call, aggregateRows),
                AggregateKind.Count => CountRows(call, aggregateRows),
                _ => Summary(call, aggregateRows),
            };

            return context.Errors > errorsBefore ? null : operand;
        }
        finally
        {
            scope.Leave(aggregateRows.Rows.Outer);
        }
    }

    // The 'let's are read where the call stands, outside of the loop of its query (107).
    private Operand? ReadAfterLets(AggregateCallExpression call, SubqueryExpression written)
    {
        var around = scope.Capture();
        var errorsBefore = context.Errors;

        new LetsBeforePlanner(scope, context, collections).Declare(
            written.Query,
            context.UsesIn(written.Query)
        );

        var value =
            context.Errors > errorsBefore
                ? null
                : ReadArgument(call with { Argument = written.WithoutLetsBefore() });

        scope.Use(around);

        return value;
    }

    private AggregateRows? Open(Expression collection)
    {
        if (
            collection.Unwrapped is SubqueryExpression { IsOfAggregate: true } aggregateQuery
            && OpenLayeredIfNeeded(aggregateQuery.Query) is { Handled: true } layered
        )
        {
            return layered.Rows;
        }

        return
            collections.Open(collection, rowName: null, allowTableCollectionQuery: true) is { } rows
            ? new AggregateRows(rows)
            : null;
    }

    // Inside an aggregate function, 'from x in <let>', 'from x in <read-values>', or 'from x in <column-values>'
    // layers the outer query's clauses over the underlying collection (087).
    private (bool Handled, AggregateRows? Rows) OpenLayeredIfNeeded(QueryBlockModel query)
    {
        if (query.IsLetSource && query.SourceSegments.Count == 1)
        {
            var segment = query.SourceSegments[0];

            if (scope.Let(segment.Text) is not { } named)
            {
                return (false, null);
            }

            if (named.Collection is null)
            {
                if (named.Value is { } value && ValueCollectionType.Of(value.Type.Name) is not null)
                {
                    scope.Report(
                        DiagnosticDescriptors.AggregateOnValueCollection,
                        segment.Location,
                        $"'{segment.Text}' is a collection of values stored in a column; only 'count(…)' is supported"
                    );
                }
                else
                {
                    scope.Report(
                        DiagnosticDescriptors.InvalidAggregateArgument,
                        segment.Location,
                        $"'{segment.Text}' is not a collection"
                    );
                }

                return (true, null);
            }

            var name = new NameExpression(query.SourceSegments, segment.Location);

            // The short form 'name.each.member' is read before the parser knows what the name selects.
            if (collections.SourceNamed(name) is { } source)
            {
                return (true, OpenSource(query, source));
            }

            return (true, OpenLayered(query, name));
        }

        if (query.SourceSegments.Count == 1 && !query.IsLetSource && !query.IsGroupSource)
        {
            var segment = query.SourceSegments[0];

            if (scope.Row(segment.Text) is not null)
            {
                scope.Report(
                    DiagnosticDescriptors.AggregateWithoutGroup,
                    segment.Location,
                    $"'{segment.Text}' is a row, not a group; add 'group {segment.Text} by … into g' or write a query without 'from', such as 'select count(from …)'"
                );

                return (true, null);
            }
        }

        if (query.SourceSegments.Count <= 1)
        {
            return (false, null);
        }

        var path = new NameExpression(query.SourceSegments, query.Location);

        if (scope.IsValueCollection(path))
        {
            var member = query.SourceSegments[query.SourceSegments.Count - 1].Text;

            scope.Report(
                DiagnosticDescriptors.AggregateOnValueCollection,
                query.Location,
                $"'{member}' is a collection of values stored in a column; only 'count(…)' is supported"
            );

            return (true, null);
        }

        if (scope.ReferenceOf(path) is { Storage: EntityMemberStorage })
        {
            return (true, OpenLayered(query, path));
        }

        return (false, null);
    }

    // As the query that the long form is: 'from x in name', where the name is of a query that selects members (098).
    private AggregateRows? OpenSource(QueryBlockModel query, SubqueryExpression source)
    {
        var written = query with
        {
            SourceSegments = new([]),
            SourceQueries = new([source]),
            IsLetSource = false,
        };

        return
            collections.Open(
                new SubqueryExpression(written, query.Location) { IsOfAggregate = true },
                rowName: null,
                allowTableCollectionQuery: true
            )
                is { } rows
            ? new AggregateRows(rows)
            : null;
    }

    // Opens an underlying named/read-values collection, binds the outer query's alias in the call-site scope,
    // and applies the outer query's clauses on top of the inner stages (preserving byte-identical SQL).
    private AggregateRows? OpenLayered(QueryBlockModel query, NameExpression sourcePath)
    {
        var innerRows = collections.Open(
            sourcePath,
            rowName: query.Alias,
            allowTableCollectionQuery: true
        );

        if (innerRows is null)
        {
            return null;
        }

        if (
            !TryPrepareLayeredSource(query, innerRows, out var selectedValue, out var distinctItems)
        )
        {
            scope.Leave(innerRows.Outer);

            return null;
        }

        var element = DeclareLayeredElement(query, innerRows, selectedValue);
        ApplyLayeredClauses(query, innerRows, element);

        return new AggregateRows(
            innerRows with
            {
                Query = query,
                Name = query.Alias,
                ReadsValues = innerRows.ReadsValues,
            },
            InnerDistinct: innerRows.IsDistinct,
            DistinctItems: distinctItems
        );
    }

    private bool TryPrepareLayeredSource(
        QueryBlockModel query,
        CollectionRows innerRows,
        out LetSymbol? selectedValue,
        out List<SqlSelectItem>? distinctItems
    )
    {
        selectedValue = null;
        distinctItems = null;

        if (innerRows.IsDistinct && !innerRows.ReadsValues)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidCollectionUse,
                query.Location,
                "distinct rows cannot be filtered or transformed again; write 'where' before 'select distinct'"
            );

            return false;
        }

        if (innerRows.IsDistinct && innerRows.ReadsValues)
        {
            distinctItems = Selected(query.Location, innerRows);
        }

        scope.Joins = innerRows.Stages.Current.FilterJoins;

        return TrySelectedValue(query.Location, innerRows, out selectedValue);
    }

    private LetSymbol? DeclareLayeredElement(
        QueryBlockModel query,
        CollectionRows innerRows,
        LetSymbol? selectedValue
    )
    {
        // A paged or grouped inner source must be sealed before outer clauses or select distinct run so they
        // operate on the inner result rather than mutating the inner page or GROUP BY.
        var mustSeal =
            (innerRows.Stages.Current.IsPaged || innerRows.Stages.Current.IsGrouped)
            && (query.Clauses.Count > 0 || (query.HasSelect && query.Select.Distinct));

        var element =
            mustSeal && innerRows.Stages.Current.IsGrouped
                ? ExportGroupedSelectedValue(
                    selectedValue,
                    innerRows.Stages.Current,
                    innerRows.Alias
                )
                : selectedValue;

        scope.Use(innerRows.Site);

        if (element is not null)
        {
            scope.Declare(query.Alias, element with { Declaration = query.Location });
        }
        else
        {
            scope.Declare(
                new RowSymbol(query.Alias, innerRows.Alias, innerRows.Entity)
                {
                    Declaration = query.Location,
                }
            );
        }

        if (mustSeal)
        {
            innerRows.Stages.Close();
        }

        return element;
    }

    private void ApplyLayeredClauses(
        QueryBlockModel query,
        CollectionRows innerRows,
        LetSymbol? element
    )
    {
        var uses = context.UsesIn(query);

        new ClausePlanner(scope, context, innerRows.Stages, uses)
        {
            Row = element is null
                ? new RowSymbol(query.Alias, innerRows.Alias, innerRows.Entity)
                : null,
            OuterNames = innerRows.Site,
            RootAlias = innerRows.Alias,
            Source = innerRows.Entity,
        }.Read(query.Clauses);

        scope.Joins = innerRows.Stages.Current.FilterJoins;
    }

    // What an outer query alias stands for when layered over an inner collection: null when it is a row.
    private bool TrySelectedValue(LocationInfo location, CollectionRows rows, out LetSymbol? value)
    {
        if (rows.Entity.Model is { CollectionOwner: not null, Record: null })
        {
            value = collections.ValueOfItem(rows.Entity, rows.Alias);

            return true;
        }

        var select = rows.Query is { HasSelect: true } ? rows.Query.Select : null;

        if (select?.Value is { } one)
        {
            var operand = new PredicateTranslator(scope).Read(one);
            var held = operand is null ? null : operand with { Sql = new GroupExpr(operand.Sql) };
            value = new LetSymbol(held, null, ReadsRow: true);

            return true;
        }

        // What selects the row of several queries (098) names its members, and is a row all the same.
        if (
            select is not null
            && !rows.Entity.IsOfQueries
            && (
                select.Composition is not null
                || select.Shape is not null
                || select.Projection.Count > 0
            )
        )
        {
            scope.Report(
                DiagnosticDescriptors.InvalidAggregateArgument,
                location,
                "a query over a named collection reads one that selects rows or one value of them"
            );

            value = null;

            return false;
        }

        if (rows.Query?.Clauses.OfType<GroupClause>().Any() == true)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidAggregateArgument,
                location,
                "a grouped collection must select a value before another query can read it, as in 'select …'"
            );

            value = null;

            return false;
        }

        value = null;

        return true;
    }

    // Reports why an expression passed to an aggregate function is not a collection or query (087).
    private Operand? RefuseNonCollection(AggregateCallExpression call)
    {
        if (call.Argument.Unwrapped is NameExpression path)
        {
            if (_paths.Refuses(path.Segments))
            {
                return null;
            }

            if (
                scope.RowsBelow.Contains(path.Segments[0].Text)
                && scope.Row(path.Segments[0].Text) is null
                && scope.Let(path.Segments[0].Text) is null
            )
            {
                scope.ReportUndeclared(path.Segments[0]);

                return null;
            }

            if (path.Segments.Count == 1)
            {
                var name = path.Segments[0].Text;

                if (scope.Row(name) is not null)
                {
                    scope.Report(
                        DiagnosticDescriptors.AggregateWithoutGroup,
                        call.Location,
                        $"'{call.Name}({name})' aggregates a group; add 'group {name} by … into g' or write a query without 'from', such as 'select {call.Name}(from …)'"
                    );

                    return null;
                }

                if (scope.Let(name) is not null)
                {
                    return InvalidArgument(
                        call.Location,
                        $"'{call.Name}' takes a collection or a query, not '{name}'"
                    );
                }
            }
            else if (scope.Row(path.Segments[0].Text) is not null)
            {
                return InvalidArgument(
                    call.Location,
                    $"'{call.Name}' takes a collection or a query, not '{path.Path}'"
                );
            }
        }

        return InvalidArgument(call.Location, $"'{call.Name}' takes a collection or a query");
    }

    private Operand? Exists(AggregateCallExpression call, AggregateRows aggregate)
    {
        var rows = aggregate.Rows;

        // Which values a page has depends on their being told apart, so it is made of the values first.
        if (aggregate.IsDistinct && rows.Stages.Current.IsPaged)
        {
            var selected = aggregate.OuterDistinct
                ? Selected(call.Location, rows)
                : aggregate.DistinctItems ?? Selected(call.Location, rows);

            if (selected is null)
            {
                return null;
            }

            var paged = Over(aggregate, selected, [], new OneExpr(GoodbType.Int));

            return new Operand(new ExistsBlockExpr(paged, Negated: false), GoodbType.Bool);
        }

        collections.CheckSelected(rows);

        var block = rows.Stages.Assemble(
            rows.Table,
            rows.Alias,
            new Selection([new ExpressionItem(new OneExpr(GoodbType.Int))], [], [])
        );

        return new Operand(
            new ExistsBlockExpr(CollectionPlanner.Unordered(block), Negated: false),
            GoodbType.Bool
        );
    }

    private Operand? AllMatch(AggregateCallExpression call, AggregateRows aggregate)
    {
        var rows = aggregate.Rows;

        if (SelectedSingleValue(rows) is not { } conditionExpr)
        {
            return InvalidArgument(
                call.Location,
                "'all' takes a query that selects a Bool condition, as in 'all(from x in … select …)'"
            );
        }

        // Distinct values or grouped rows must be evaluated before paging so skip/take slice the grouped or distinct
        // sequence without moving aggregates outside GROUP BY.
        if (rows.Stages.Current.IsPaged && (aggregate.IsDistinct || rows.Stages.Current.IsGrouped))
        {
            return AllMatchProjectedPaged(aggregate, conditionExpr, distinct: aggregate.IsDistinct);
        }

        if (rows.Stages.Current.IsPaged)
        {
            rows.Stages.Close();
        }

        scope.Joins = rows.Stages.Current.FilterJoins;

        if (AggregateOperands.AllCondition(scope, conditionExpr) is not { } operand)
        {
            return null;
        }

        if (rows.Stages.Current.IsGrouped)
        {
            rows.Stages.Current.Having.Add(new NotTrueExpr(operand.Sql));
        }
        else
        {
            rows.Stages.Current.Where.Add(new NotTrueExpr(operand.Sql));
        }

        var block = rows.Stages.Assemble(
            rows.Table,
            rows.Alias,
            new Selection([new ExpressionItem(new OneExpr(GoodbType.Int))], [], [])
        );

        return new Operand(
            new ExistsBlockExpr(CollectionPlanner.Unordered(block), Negated: true),
            GoodbType.Bool
        );
    }

    private Operand? AllMatchProjectedPaged(
        AggregateRows aggregate,
        Expression conditionExpr,
        bool distinct
    )
    {
        var joins = new List<SqlJoin>();
        scope.Joins = joins;

        if (AggregateOperands.AllCondition(scope, conditionExpr) is not { } operand)
        {
            return null;
        }

        return AllMatchProjected(aggregate, operand, joins, distinct);
    }

    private Operand AllMatchProjected(
        AggregateRows aggregate,
        Operand operand,
        IReadOnlyList<SqlJoin> joins,
        bool distinct
    )
    {
        var rows = aggregate.Rows;
        var told = !distinct || aggregate.OuterDistinct ? null : aggregate.DistinctItems;
        var output = PredicateTranslator.Output(operand);

        var values = rows.Stages.Assemble(
            rows.Table,
            rows.Alias,
            new Selection(
                [
                    .. told ?? [],
                    new ExpressionItem(output, ValueName) { ValueType = GoodbType.Bool },
                ],
                joins,
                []
            )
            {
                Distinct = distinct,
            }
        );

        if (distinct)
        {
            context.CheckDistinct(values);
        }

        var column = new ColumnExpr(
            RowsName,
            ValueName,
            StoredColumn.TypeOf(output, GoodbType.Bool)
        );

        var outer = new SelectBlock(
            new BlockSource(values, RowsName),
            [new ExpressionItem(new OneExpr(GoodbType.Int))]
        )
        {
            Where = [new NotTrueExpr(column)],
        };

        return new Operand(new ExistsBlockExpr(outer, Negated: true), GoodbType.Bool);
    }

    private Operand? CountRows(AggregateCallExpression call, AggregateRows aggregate)
    {
        var rows = aggregate.Rows;

        var selected =
            aggregate.OuterDistinct ? Selected(call.Location, rows)
            : aggregate.InnerDistinct ? aggregate.DistinctItems
            : null;

        if (aggregate.IsDistinct && selected is null)
        {
            return null;
        }

        if (!aggregate.OuterDistinct)
        {
            collections.CheckSelected(rows);
        }

        var count = new AggregateExpr(AggregateFunction.Count, null, GoodbType.Int, GoodbType.Int);

        var block =
            rows.Stages.Current.IsPaged || rows.Stages.Current.IsGrouped || aggregate.IsDistinct
                ? Over(
                    aggregate,
                    selected ?? [new ExpressionItem(new OneExpr(GoodbType.Int))],
                    [],
                    count
                )
                : CollectionPlanner.Unordered(
                    rows.Stages.Assemble(
                        rows.Table,
                        rows.Alias,
                        new Selection([new ExpressionItem(count)], [], [])
                    )
                );

        return new Operand(new ScalarExpr(block), GoodbType.Int);
    }

    private Operand? Summary(AggregateCallExpression call, AggregateRows aggregate)
    {
        var rows = aggregate.Rows;
        var joins = new List<SqlJoin>();
        scope.Joins = joins;

        if (SelectedSingleValue(rows) is not { } valueExpr)
        {
            return InvalidArgument(
                call.Location,
                $"'{call.Name}' takes a query that selects one value, as in '{call.Name}(from x in … select …)'"
            );
        }

        var told = aggregate.OuterDistinct ? null : aggregate.DistinctItems;
        var value = new PredicateTranslator(scope).Read(valueExpr);

        if (
            value is null
            || AggregateOperands.SummaryResultType(scope, call, value.Type) is not { } type
        )
        {
            return null;
        }

        var function = AggregateOperands.SummaryFunction(call.Kind);

        var sql = PredicateTranslator.Output(value);
        var block = Aggregated(aggregate, joins, function, sql, value.Type, type, told);

        return new Operand(new ScalarExpr(block), type)
        {
            Absence =
                call.Kind == AggregateKind.Sum ? Absence.None : value.Absence | Absence.Possible,
            // The greatest and the least are values of those compared, and keep their C# type (045); those that an
            // entity holds for a collection are of the base that it is declared with.
            Converted =
                call.Kind is AggregateKind.Min or AggregateKind.Max && !rows.ReadsValues
                    ? value.CSharp
                    : null,
            Scalar =
                call.Kind is AggregateKind.Min or AggregateKind.Max && !rows.ReadsValues
                    ? value.ScalarName
                    : null,
        };
    }

    private SelectBlock Aggregated(
        AggregateRows aggregate,
        IReadOnlyList<SqlJoin> joins,
        AggregateFunction function,
        SqlExpr value,
        GoodbType valueType,
        GoodbType type,
        IReadOnlyList<SqlSelectItem>? told
    )
    {
        var rows = aggregate.Rows;
        var item = new ExpressionItem(value) { ValueType = valueType };

        if (!rows.Stages.Current.IsPaged && !rows.Stages.Current.IsGrouped && !aggregate.IsDistinct)
        {
            var direct = CollectionPlanner.Unordered(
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
            aggregate,
            [.. told ?? [], item with { Alias = ValueName }],
            joins,
            new AggregateExpr(function, column, valueType, type)
        );
    }

    // What is read of the values the rows are made of first.
    private SelectBlock Over(
        AggregateRows aggregate,
        IReadOnlyList<SqlSelectItem> items,
        IReadOnlyList<SqlJoin> joins,
        SqlExpr read
    )
    {
        var rows = aggregate.Rows;

        var values = rows.Stages.Assemble(
            rows.Table,
            rows.Alias,
            new Selection(items, joins, []) { Distinct = aggregate.IsDistinct }
        );

        var source = rows.Stages.Current.IsPaged ? values : CollectionPlanner.Unordered(values);

        context.CheckDistinct(source);

        return new SelectBlock(
            new BlockSource(source, RowsName) { IsReadByAggregateAlone = true },
            [new ExpressionItem(read)]
        );
    }

    // What a distinct query selects, which is what is told apart.
    private List<SqlSelectItem>? Selected(LocationInfo location, CollectionRows rows)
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
            scope.Report(
                DiagnosticDescriptors.InvalidCollectionUse,
                location,
                "distinct rows are told apart by the values they select"
            );

            return null;
        }

        var previousJoins = scope.Joins;
        var joins = new List<SqlJoin>();
        scope.Joins = joins;
        var items = new List<SqlSelectItem>();

        try
        {
            foreach (var value in values)
            {
                if (translator.Read(value) is { } operand)
                {
                    items.Add(
                        new ExpressionItem(
                            PredicateTranslator.Output(operand),
                            ValueName + items.Count
                        )
                        {
                            ValueType = operand.Type,
                        }
                    );
                }
            }
        }
        finally
        {
            scope.Joins = previousJoins;
        }

        rows.Stages.Current.FilterJoins.AddRange(joins);

        return items;
    }

    // The single expression selected by an aggregate query, including 'select x' when 'x' is a value element (087).
    private Expression? SelectedSingleValue(CollectionRows rows)
    {
        if (rows.Query is not { HasSelect: true } query)
        {
            return null;
        }

        if (query.Select.Value is { } value)
        {
            return value;
        }

        if (
            query.Select.Shape is null
            && query.Select.Composition is null
            && query.Select.Projection.Count == 0
            && scope.Let(query.Alias) is { Value: not null }
        )
        {
            return Name([Segment(query.Alias, query.Location)], query.Location);
        }

        return null;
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

        if (select.Shape is { } shape)
        {
            return ShapeValues(
                shape.Nodes,
                rows.Entity,
                [Segment(rows.Name, rows.Query!.Location)]
            );
        }

        if (select.Projection.Count > 0)
        {
            return [.. select.Projection.Select(x => ShapePlanner.RowMember(rows, x))];
        }

        return rows.Query is { } query && scope.Let(query.Alias) is { Value: not null }
            ? [Name([Segment(query.Alias, query.Location)], query.Location)]
            : [];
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

            var member = new List<NameSegment>(path) { Segment(node.Name, node.Location) };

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
                // The first value of the key tells it, or of the referenced unique key when the target has none.
                var keyColumns = context.Entities.KeyOf(target, context.Convention).Columns;

                var referenceColumns =
                    keyColumns.Count == 0
                        ? context.Entities.ColumnsOf(entity, reference, context.Convention)
                        : [];

                var keyPath =
                    keyColumns.Count > 0 ? keyColumns[0].Path
                    : referenceColumns.Count > 0 ? referenceColumns[0].Path
                    : new EquatableArray<string>([]);

                if (keyPath.Count > 0)
                {
                    values.Add(
                        Name(
                            [.. member, .. keyPath.Select(x => Segment(x, node.Location))],
                            node.Location
                        )
                    );
                }
            }

            values.AddRange(ShapeValues(node.Children, target, member));
        }

        return values;
    }

    private bool CanBeRead(SelectShape shape, CollectionRows rows)
    {
        var isValid = new ShapeValidator(
            context.Query.Name,
            context.Entities,
            context.Diagnostics,
            context.Names
        ).Validate(shape.Nodes, rows.Entity, recordType: null, into: null, isElement: true);

        // Also where the schema is what is wrong, and nothing was reported here.
        context.IsUnreadable |= !isValid;

        return isValid;
    }

    private Operand? InvalidArgument(LocationInfo location, string message)
    {
        scope.Report(DiagnosticDescriptors.InvalidAggregateArgument, location, message);

        return null;
    }

    private static LetSymbol? ExportGroupedSelectedValue(
        LetSymbol? selectedValue,
        Stage stage,
        string rootAlias
    )
    {
        if (selectedValue?.Value is not { Key: null } value)
        {
            return selectedValue;
        }

        stage.ExportNamed(PredicateTranslator.Output(value), value.Type, ValueName);

        return selectedValue with
        {
            Value = value.AsColumn(rootAlias, ValueName),
        };
    }

    private static NameSegment Segment(string text, LocationInfo location) => new(text, location);

    private static NameExpression Name(List<NameSegment> path, LocationInfo location) =>
        new(new EquatableArray<NameSegment>([.. path]), location);

    // Aggregate-specific distinct metadata layered around an opened CollectionRows.
    private sealed record AggregateRows(
        CollectionRows Rows,
        bool InnerDistinct = false,
        IReadOnlyList<SqlSelectItem>? DistinctItems = null
    )
    {
        public bool OuterDistinct => Rows.IsDistinct;

        public bool IsDistinct => InnerDistinct || OuterDistinct;
    }
}
