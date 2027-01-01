using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The rows of a named query that the statement computes once (107).</summary>
/// <param name="Name">The name that the statement holds them by.</param>
/// <param name="Row">What one of them is.</param>
/// <param name="Order">The order that the query gives them, whose columns have no alias yet.</param>
internal sealed record HeldRows(
    string Name,
    CatalogEntity Row,
    IReadOnlyList<SqlOrderExpr> Order
)
{
    public IReadOnlyList<SqlOrderExpr> OrderOf(string alias) =>
        [.. Order.Select(x => x with { Expr = (ColumnExpr)x.Expr with { Alias = alias } })];
}

/// <summary>
/// Holds the rows of a query that a <c>let</c> names (107), and writes the query that reads them: the same one, with no
/// clause, over the rows that are held.
/// </summary>
internal sealed class HeldQueryPlanner(
    UnitScope scope,
    PlanningContext context,
    CollectionPlanner collections
)
{
    private const string PlaceColumn = "__place";
    private const string RowsAlias = "__rows";

    /// <summary>The query that reads the rows, or <see langword="null"/> after reporting what is wrong with them.</summary>
    public SubqueryExpression? Hold(string name, SubqueryExpression written)
    {
        var query = written.Query;

        if (query.Select.IsOfTheRow && !query.ReadsQueries)
        {
            return HoldRowsOfAnEntity(name, written);
        }

        var named = query.Select.Value is { } value
            ? query with
            {
                Select = query.Select with
                {
                    Value = null,
                    Composition = new FreeComposition(
                        new EquatableArray<CompositionMember>([
                            new CompositionMember(HeldValueExpr.Column, value, value.Location),
                        ])
                    ),
                },
            }
            : query;

        var planned = new CombinedRowsPlanner(scope, context, collections).PlanAlone(
            written with
            {
                Query = named,
            }
        );

        if (planned is not var (block, members))
        {
            return null;
        }

        var columns = members.Select(x => new CombinedColumn(x.Name, x.Stored)).ToList();
        var row = CombinedRow.Of(query.Alias, members, context.Module);

        return Held(name, written, block, columns, row, Reading(query, members));
    }

    private SubqueryExpression? HoldRowsOfAnEntity(string name, SubqueryExpression written)
    {
        var errorsBefore = context.Errors;

        if (collections.Open(written, rowName: null) is not { } rows)
        {
            return null;
        }

        scope.Leave(rows.Outer);

        if (context.Errors > errorsBefore)
        {
            return null;
        }

        var columns = CommandStatements.ColumnsOfTheTable(
            rows.Entity,
            context.Entities,
            context.Convention
        );

        var items = columns
            .Select(x => new ExpressionItem(x with { Alias = rows.Alias }, x.Column)
            {
                ValueType = x.Type,
            })
            .ToList();

        var block = rows.Stages.Assemble(
            rows.Table,
            rows.Alias,
            new Selection(items, [], []) { Distinct = written.Query.Select.Distinct }
        );

        return Held(
            name,
            written,
            block,
            [.. columns.Select(x => new CombinedColumn(x.Column, x.Stored))],
            rows.Entity,
            written.Query.Select
        );
    }

    private SubqueryExpression? Held(
        string name,
        SubqueryExpression written,
        SelectBlock block,
        List<CombinedColumn> columns,
        CatalogEntity row,
        SelectModel select
    )
    {
        var errorsBefore = context.Errors;
        context.CheckDistinct(block);

        if (context.Errors > errorsBefore)
        {
            return null;
        }

        var order = OrderOf(ref block, columns);
        var held = new HeldRows(context.ComputedAlias(name), row, order);

        context.Held.Add(new HeldBlock(held.Name, Converted(block, columns)));

        var read = written.Query with
        {
            Select = select with { Distinct = false },
            Clauses = new EquatableArray<QueryClause>([]),
            SourceQueries = new EquatableArray<SubqueryExpression>([]),
            LetsBefore = new EquatableArray<LetClause>([]),
            IsLetSource = false,
        };

        context.HeldQueries[read] = held;

        return written with
        {
            Query = read,
        };
    }

    // The rows of a 'WITH' have no order, so their place is one of their columns. Distinct rows are ordered by what they
    // have, and a place would make them all different.
    private static IReadOnlyList<SqlOrderExpr> OrderOf(
        ref SelectBlock block,
        List<CombinedColumn> columns
    )
    {
        if (block.OrderBy.Count == 0)
        {
            return [];
        }

        if (block.Distinct)
        {
            var items = block.Items.Cast<ExpressionItem>().ToList();

            return
            [
                .. block.OrderBy.Select(x =>
                {
                    var column = columns[items.FindIndex(item => Equals(item.Expr, x.Expr))];

                    return x with
                    {
                        Expr = new ColumnExpr(null, column.Name, column.Stored),
                    };
                }),
            ];
        }

        var place = new ExpressionItem(new RowNumberExpr(block.OrderBy), PlaceColumn)
        {
            ValueType = GoodbType.Long,
        };

        block = CollectionPlanner.Unordered(block with { Items = [.. block.Items, place] });
        columns.Add(new CombinedColumn(PlaceColumn, StoredType.Plain(GoodbType.Long)));

        return
        [
            new SqlOrderExpr(
                new ColumnExpr(null, PlaceColumn, StoredType.Plain(GoodbType.Long)),
                Descending: false,
                GoodbType.Long,
                CanBeNull: false
            ),
        ];
    }

    // Each column is kept as the type that it is read as.
    private static SelectBlock Converted(SelectBlock block, IReadOnlyList<CombinedColumn> columns) =>
        new(
            new CombinedSource(
                new EquatableArray<SelectBlock>([block]),
                RowsAlias,
                new EquatableArray<CombinedColumn>([.. columns])
            ),
            [
                .. columns.Select(x => new ExpressionItem(
                    new ColumnExpr(RowsAlias, x.Name, x.Stored),
                    x.Name
                )),
            ]
        );

    // What the query selects, read from the rows that hold it.
    private static SelectModel Reading(
        QueryBlockModel query,
        IReadOnlyList<PropertyModel> members
    )
    {
        var select = query.Select;

        if (select.Value is { } value)
        {
            return select with { Value = Member(query, HeldValueExpr.Column, value.Location) };
        }

        if (select.Composition is { } composition)
        {
            return select with
            {
                Composition = new FreeComposition(
                    new EquatableArray<CompositionMember>([
                        .. composition.Members.Select(x =>
                            x with
                            {
                                Value = Member(query, x.Name, x.Location),
                            }
                        ),
                    ])
                ),
            };
        }

        if (select.Shape is { } shape)
        {
            return select with
            {
                Shape = new SelectShape(
                    new EquatableArray<ShapeNode>([
                        .. shape.Nodes.Select(x =>
                            x.Value is null
                                ? x
                                : x with
                                {
                                    Value = Member(query, x.Name, x.Location),
                                }
                        ),
                    ])
                ),
            };
        }

        return select with
        {
            Projection = new EquatableArray<SelectedMember>([
                .. members.Select(x => new SelectedMember(
                    x.Name,
                    select.Projection.FirstOrDefault(y => y.Name == x.Name)?.Location
                        ?? query.Location
                )),
            ]),
        };
    }

    private static NameExpression Member(
        QueryBlockModel query,
        string name,
        LocationInfo location
    ) =>
        new(
            new EquatableArray<NameSegment>([
                new NameSegment(query.Alias, location),
                new NameSegment(name, location),
            ]),
            location
        );
}
