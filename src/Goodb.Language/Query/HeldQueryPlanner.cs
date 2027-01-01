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
/// <param name="Source">The source that reads them, by the name that they have there.</param>
/// <param name="Row">What one of them is.</param>
/// <param name="Order">The order that the query gives them, whose columns have no alias yet.</param>
internal sealed record HeldRows(
    System.Func<string, RowSource> Source,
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

    private readonly List<SqlJoin> _joins = [];

    /// <summary>The query that reads the rows, or <see langword="null"/> after reporting what is wrong with them.</summary>
    /// <param name="name">The name of the query.</param>
    /// <param name="written">The query.</param>
    /// <param name="call">What it calls, which may give another value each time.</param>
    public SubqueryExpression? Hold(
        string name,
        SubqueryExpression written,
        FunctionExpression call
    )
    {
        var why =
            $"'{name}' calls '{call.Written}', which may give another value each time, and its rows are read more than once";

        // What it reads through a reference of a row around is joined where its rows are computed.
        var around = scope.Joins;
        scope.Joins = _joins;
        var held = Plan(name, why, written);
        scope.Joins = around;

        return held;
    }

    private SubqueryExpression? Plan(string name, string why, SubqueryExpression written)
    {
        var query = written.Query;

        if (query.Select.IsOfTheRow && !query.ReadsQueries)
        {
            return HoldRowsOfAnEntity(name, why, written);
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

        var planned = new CombinedRowsPlanner(scope, context, collections)
        {
            HeldFor = $"{why}, so they are computed once",
            Named = name,
        }.PlanAlone(written with { Query = named });

        if (planned is not var (block, members))
        {
            return null;
        }

        var columns = members.Select(x => new CombinedColumn(x.Name, x.Stored)).ToList();
        var row = CombinedRow.Of(query.Alias, members, context.Module);

        return ReadingHeld(name, why, written, block, columns, row, Reading(query, members));
    }

    private SubqueryExpression? HoldRowsOfAnEntity(
        string name,
        string why,
        SubqueryExpression written
    )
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

        return ReadingHeld(
            name,
            why,
            written,
            block,
            [.. columns.Select(x => new CombinedColumn(x.Column, x.Stored))],
            rows.Entity,
            written.Query.Select
        );
    }

    private SubqueryExpression? ReadingHeld(
        string name,
        string why,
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

        var (rows, kept, order) = WithTheirPlace(block, columns);

        if (SourceOf(name, why, written, Converted(rows, kept), kept) is not { } source)
        {
            return null;
        }

        var read = written.Query with
        {
            Select = select with { Distinct = false },
            Clauses = new EquatableArray<QueryClause>([]),
            SourceQueries = new EquatableArray<SubqueryExpression>([]),
            LetsBefore = new EquatableArray<LetClause>([]),
            IsLetSource = false,
        };

        context.HeldQueries[read] = new HeldRows(source, row, order);

        return written with
        {
            Query = read,
        };
    }

    private System.Func<string, RowSource>? SourceOf(
        string name,
        string why,
        SubqueryExpression written,
        SelectBlock rows,
        IReadOnlyList<CombinedColumn> columns
    )
    {
        if (!scope.IsInLoop)
        {
            var held = context.ComputedAlias(name);
            context.Held.Add(new HeldBlock(held, rows));

            return alias => new HeldSource(held, alias);
        }

        // A list of SQLite holds no bytes.
        var ofARow = new EquatableArray<CombinedColumn>([.. columns]);

        var packed = columns.Any(x => x.Stored.Value.IsBinary)
            ? null
            : scope.ValuesOfTheLoop?.Pack(name, rows, ofARow, _joins);

        if (packed is null)
        {
            scope.Report(
                DiagnosticDescriptors.ArgumentNotHeld,
                written.Location,
                $"{why}; they cannot be computed once for each row around it here. Name the query before the main 'from', where it reads nothing of the row, or read '{name}' once"
                    + PureAdvice.For(context.ImpureFunctionsIn(written))
            );

            return null;
        }

        return alias => new PackedSource(packed, alias, ofARow);
    }

    // The rows of a 'WITH' have no order, so their place is one of their columns. Distinct rows are ordered by what they
    // have, and a place would make them all different.
    private static (
        SelectBlock Rows,
        IReadOnlyList<CombinedColumn> Columns,
        IReadOnlyList<SqlOrderExpr> Order
    ) WithTheirPlace(SelectBlock block, List<CombinedColumn> columns)
    {
        if (block.OrderBy.Count == 0)
        {
            return (block, columns, []);
        }

        if (block.Distinct)
        {
            return (block, columns, OrderOfDistinct(block, columns));
        }

        var place = new ExpressionItem(new RowNumberExpr(block.OrderBy), PlaceColumn)
        {
            ValueType = GoodbType.Long,
        };

        return (
            CollectionPlanner.Unordered(block with { Items = [.. block.Items, place] }),
            [.. columns, new CombinedColumn(PlaceColumn, StoredType.Plain(GoodbType.Long))],
            [
                new SqlOrderExpr(
                    new ColumnExpr(null, PlaceColumn, StoredType.Plain(GoodbType.Long)),
                    Descending: false,
                    GoodbType.Long,
                    CanBeNull: false
                ),
            ]
        );
    }

    // The keys may leave some of the rows equal, and every column makes the order one of the rows, which are all different.
    private static List<SqlOrderExpr> OrderOfDistinct(
        SelectBlock block,
        List<CombinedColumn> columns
    )
    {
        var items = block.Items.Cast<ExpressionItem>().ToList();
        var ordered = new HashSet<int>();
        var order = new List<SqlOrderExpr>();

        foreach (var key in block.OrderBy)
        {
            var index = items.FindIndex(x => Equals(x.Expr, key.Expr));

            if (ordered.Add(index))
            {
                order.Add(key with { Expr = Column(index) });
            }
        }

        order.AddRange(
            Enumerable
                .Range(0, columns.Count)
                .Where(x => !ordered.Contains(x))
                .Select(x => new SqlOrderExpr(
                    Column(x),
                    Descending: false,
                    columns[x].Stored.Value,
                    CanBeNull: true
                ))
        );

        return order;

        ColumnExpr Column(int index) => new(null, columns[index].Name, columns[index].Stored);
    }

    // Each column is kept as the type that it is read as.
    private static SelectBlock Converted(
        SelectBlock block,
        IReadOnlyList<CombinedColumn> columns
    ) =>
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
    private static SelectModel Reading(QueryBlockModel query, IReadOnlyList<PropertyModel> members)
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
