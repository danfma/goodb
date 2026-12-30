using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The clauses that apply before one page: what a clause after it applies to is that page.</summary>
internal sealed class Stage
{
    /// <summary>The joins of <c>join</c> and <c>let</c>, with what they need, in the order they are read.</summary>
    public List<SqlJoinClause> Steps { get; } = [];

    public List<SqlExpr> Where { get; } = [];

    public List<SqlGroupExpr> GroupBy { get; } = [];

    public List<SqlExpr> Having { get; } = [];

    /// <summary>Pre-selected outputs exported when a grouped stage is sealed by a page (087).</summary>
    public List<ExpressionItem> Exports { get; } = [];

    public List<SqlJoin> FilterJoins { get; set; } = [];

    public List<SqlOrderExpr> OrderBy { get; } = [];

    public List<SqlJoin> OrderJoins { get; set; } = [];

    public SqlLimit? Take { get; set; }

    public SqlLimit? Skip { get; set; }

    /// <summary>The alias introduced by <c>group … into &lt;name&gt;</c> in this stage, if grouped (087).</summary>
    public string? GroupAlias { get; set; }

    /// <summary>Whether this stage has been closed into a derived source by a page boundary (087).</summary>
    public bool IsClosed { get; set; }

    /// <summary>Whether a <c>join</c> may give a row of the source more than once.</summary>
    public bool MayRepeatRows { get; set; }

    public bool IsPaged => Take is not null || Skip is not null;

    public bool IsGrouped => GroupBy.Count > 0;

    /// <summary>The conditions as a block has them, all of which apply.</summary>
    public IReadOnlyList<SqlExpr> Conditions =>
        SharedPartGuards.WithoutNeedless(Where, AfterComputed());

    // The aliases of the values that are computed for each row, and of the joins that read one of them.
    private HashSet<string> AfterComputed() =>
        Steps
            .Concat(FilterJoins)
            .Aggregate(
                new HashSet<string>(),
                (late, step) =>
                    step switch
                    {
                        ComputeJoin x => [.. late, x.Alias],
                        SqlJoin x when SqlRewriter.Reads(x.On).Any(late.Contains) =>
                        [
                            .. late,
                            x.Target.Alias!,
                        ],
                        _ => late,
                    }
            );

    /// <summary>
    /// Exports <paramref name="expr"/> as a named column of this stage, reusing an identical export when present (087).
    /// </summary>
    public string Export(SqlExpr expr, GoodbType type, string aliasPrefix)
    {
        if (Exports.FirstOrDefault(x => Equals(x.Expr, expr)) is { Alias: { } existing })
        {
            return existing;
        }

        var alias = aliasPrefix + Exports.Count;
        Exports.Add(new ExpressionItem(expr, alias) { ValueType = type });

        return alias;
    }

    /// <summary>Exports <paramref name="expr"/> under an explicit <paramref name="alias"/> on this stage (087).</summary>
    public void ExportNamed(SqlExpr expr, GoodbType type, string alias) =>
        Exports.Add(new ExpressionItem(expr, alias) { ValueType = type });

    /// <summary>Whether <paramref name="columnName"/> names an expression exported by this stage.</summary>
    public bool HasExportedColumn(string columnName) => Exports.Any(x => x.Alias == columnName);
}

/// <summary>What a block returns.</summary>
/// <param name="Items">The select list.</param>
/// <param name="Joins">The joins the select list needs.</param>
/// <param name="RootItems">The columns of the row, which a page is chosen with.</param>
internal sealed record Selection(
    IReadOnlyList<SqlSelectItem> Items,
    IReadOnlyList<SqlJoin> Joins,
    IReadOnlyList<SqlSelectItem> RootItems
)
{
    public bool Distinct { get; init; }

    /// <summary>Whether it reads collections or queries, which are read for the rows of the page only.</summary>
    public bool ReadsChildren { get; init; }

    /// <summary>The lock on the rows (059), which goes to the block that chooses them.</summary>
    public SqlRowLock? Lock { get; init; }
}

/// <summary>Puts the stages of a query together as blocks, each the source of the next one (026).</summary>
internal sealed class QueryStages
{
    private static readonly SqlRewriter WithoutGroups = new(x => x) { DropsGroups = true };

    private readonly List<Stage> _closed = [];

    public Stage Current { get; private set; } = new();

    /// <summary>
    /// The order the source has of its own, which leaves no two rows equal: that of a <c>List</c> (030). The keys of
    /// every stage go before it.
    /// </summary>
    public IReadOnlyList<SqlOrderExpr> SourceOrder { get; set; } = [];

    /// <summary>Whether any stage so far carries an explicit <c>order by</c> clause.</summary>
    public bool HasOrder => All.Any(x => x.OrderBy.Count > 0);

    private IEnumerable<Stage> All => _closed.Append(Current);

    /// <summary>Makes what was read so far the source of what follows.</summary>
    public void Close()
    {
        Current.IsClosed = true;
        _closed.Add(Current);
        Current = new Stage();
    }

    /// <summary>The aliases of <see cref="ComputeJoin"/> steps introduced in stages strictly after <paramref name="stage"/>.</summary>
    public HashSet<string> ComputedAliasesAfter(Stage stage)
    {
        var seen = false;
        var aliases = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var candidate in All)
        {
            if (ReferenceEquals(candidate, stage))
            {
                seen = true;

                continue;
            }

            if (!seen)
            {
                continue;
            }

            foreach (var compute in candidate.Steps.OfType<ComputeJoin>())
            {
                aliases.Add(compute.Alias);
            }
        }

        return aliases;
    }

    /// <param name="from">The source of the rows.</param>
    /// <param name="alias">The alias of the row, or null in a statement that writes none.</param>
    /// <param name="selection">What is returned.</param>
    public SelectBlock Assemble(RowSource from, string? alias, Selection selection)
    {
        SelectBlock? rows = null;
        List<SqlOrderExpr> keys = [.. SourceOrder];

        foreach (var stage in _closed)
        {
            var stageKeys = Order(stage, keys);

            if (
                alias is not null
                && NeedsGroupSeal(stage, stage.Exports, stageKeys, distinct: false)
            )
            {
                rows = SealGroupedBlock(
                    stage,
                    from,
                    alias,
                    stage.Exports,
                    [],
                    rows,
                    stageKeys,
                    distinct: false,
                    rowLock: null,
                    out keys
                );

                continue;
            }

            var exported = new List<ExpressionItem>(stage.Exports);

            keys =
                stage.IsGrouped && alias is not null
                    ? ExportGroupedOrderKeys(stageKeys, exported, alias)
                    : stageKeys;

            var part = new SelectBlock(from, [.. exported])
            {
                Joins = [.. Join(stage.Steps, stage.FilterJoins, stage.OrderJoins)],
                Where = [.. stage.Conditions],
                GroupBy = [.. stage.GroupBy],
                Having = [.. stage.Having],
                OrderBy = [.. stageKeys],
                Take = stage.Take,
                Skip = stage.Skip,
            };

            rows = Over(rows, part, alias);
        }

        var order = Order(Current, keys);

        if (selection.Distinct)
        {
            order = OrderOfDistinct(order, selection);
        }

        if (
            alias is not null
            && NeedsGroupSeal(Current, selection.Items, order, selection.Distinct)
        )
        {
            return SealGroupedBlock(
                Current,
                from,
                alias,
                selection.Items,
                selection.Joins,
                rows,
                order,
                selection.Distinct,
                selection.Lock,
                out _
            );
        }

        if (Current.IsPaged && selection.ReadsChildren && !selection.Distinct && !Current.IsGrouped)
        {
            return Paged(from, alias!, selection, rows, order);
        }

        var block = new SelectBlock(from, [.. selection.Items])
        {
            Joins =
            [
                .. Join(Current.Steps, selection.Joins, Current.FilterJoins, Current.OrderJoins),
            ],
            Where = [.. Current.Conditions],
            GroupBy = [.. Current.GroupBy],
            Having = [.. Current.Having],
            OrderBy = [.. order],
            Take = Current.Take,
            Skip = Current.Skip,
            Distinct = selection.Distinct,
            Lock = selection.Lock,
            // A row that a join gives twice has one place in the order of the source and two among the rows.
            IsOrderTotal = SourceOrder.Count > 0 && !All.Any(x => x.MayRepeatRows),
        };

        return Over(rows, block, alias);
    }

    // Equal rows of a distinct result are one, so only what it selects can order it. A key that chose an earlier page
    // and is not selected says nothing of the result where it has keys of its own. A key is written as it is selected.
    private List<SqlOrderExpr> OrderOfDistinct(List<SqlOrderExpr> order, Selection selection)
    {
        var computed = All.SelectMany(x => x.Steps)
            .OfType<ComputeJoin>()
            .ToDictionary(x => x.Alias, x => x.Value);

        var held = HeldKeys(selection.Joins);
        var selected = SelectedValues(selection.Items).ToLookup(x => Meaning(x, computed, held));
        var hasOwnKeys = Current.OrderBy.Count > 0;

        return
        [
            .. order
                .Where(x => !SourceOrder.Any(source => ReferenceEquals(source, x)))
                .Select(x =>
                    (Key: x, Value: selected[Meaning(x.Expr, computed, held)].FirstOrDefault())
                )
                .Where(x => x.Value is not null || !hasOwnKeys || Current.OrderBy.Contains(x.Key))
                .Select(x => x.Value is null ? x.Key : x.Key with { Expr = x.Value }),
        ];
    }

    // Two ways to write one value are the same: with parentheses, by the name of a 'let', or as a computed Decimal is
    // selected, fitted to the type of C#, or as the key of a joined row, which the row that refers holds too. A name
    // inside an expression stays a name: values made of one another would double with each 'let'.
    private static SqlExpr Meaning(
        SqlExpr value,
        IReadOnlyDictionary<string, SqlExpr> computed,
        IReadOnlyDictionary<(string? Alias, string Column), ColumnExpr> held
    ) =>
        WithoutGroups.Rewrite(value) switch
        {
            FitExpr fitted => Meaning(fitted.Operand, computed, held),
            ColumnExpr x when computed.TryGetValue(x.Alias!, out var named) => Meaning(
                named,
                computed,
                held
            ),
            ColumnExpr x when held.TryGetValue((x.Alias, x.Column), out var holder) => Meaning(
                holder,
                computed,
                held
            ),
            // What the column is in a key says nothing of its value.
            ColumnExpr x => x with { Key = KeyStanding.None },
            var bare => bare,
        };

    // The columns of the keys of the rows that the result joins, each with the one that refers to it. An optional
    // reference of several columns may share one, which has a value where the joined row has none.
    private static Dictionary<(string? Alias, string Column), ColumnExpr> HeldKeys(
        IEnumerable<SqlJoinClause> joins
    ) =>
        joins
            .OfType<SqlJoin>()
            .Where(x => x.Kind == JoinKind.Inner || x.On is ComparisonExpr)
            .SelectMany(x =>
                Equalities(x.On)
                    .Where(pair => pair.Referred.Alias == x.Target.Alias)
                    .Select(pair => (pair.Referred, pair.Holder))
            )
            .GroupBy(x => (x.Referred.Alias, x.Referred.Column))
            .ToDictionary(x => x.Key, x => x.First().Holder);

    private static IEnumerable<(ColumnExpr Holder, ColumnExpr Referred)> Equalities(SqlExpr on) =>
        on switch
        {
            LogicalExpr { Operator: LogicalOperator.And } both =>
            [
                .. Equalities(both.Left),
                .. Equalities(both.Right),
            ],
            ComparisonExpr
            {
                Operator: ComparisonOperator.Equal,
                Left: ColumnExpr holder,
                Right: ColumnExpr referred
            } => [(holder, referred)],
            _ => [],
        };

    private static List<SqlExpr> SelectedValues(IReadOnlyList<SqlSelectItem> items) =>
        [.. items.OfType<ExpressionItem>().Select(x => x.Expr)];

    // The page is chosen before the collections are read (016 FR-021), by a block with the joins that its
    // conditions and keys need. The block around it sorts again, so it needs those of the keys too.
    private SelectBlock Paged(
        RowSource from,
        string alias,
        Selection selection,
        SelectBlock? rows,
        List<SqlOrderExpr> order
    )
    {
        var late = ResultOnly(Current, order);

        // After a grouped stage, BlockSealer exports only the grouped columns outer reads instead of entity columns.
        var pageItems = _closed.Any(x => x.IsGrouped)
            ? new EquatableArray<SqlSelectItem>([])
            : new EquatableArray<SqlSelectItem>([.. selection.RootItems]);

        var page = new SelectBlock(from, pageItems)
        {
            Joins =
            [
                .. Join(
                    Current.Steps.Where(x => !late.Contains(x)),
                    Current.FilterJoins,
                    Current.OrderJoins
                ),
            ],
            Where = [.. Current.Conditions],
            OrderBy = [.. order],
            Take = Current.Take,
            Skip = Current.Skip,
            // Here, so that the rows of the page are locked and no other.
            Lock = selection.Lock,
        };

        var outer = new SelectBlock(from, [.. selection.Items])
        {
            // Last, as a late value can read the joins before it.
            Joins = [.. Join(selection.Joins, Current.OrderJoins, late)],
            OrderBy = [.. order],
        };

        return BlockSealer.Seal(Over(rows, page, alias), outer, alias);
    }

    private static bool NeedsGroupSeal(
        Stage stage,
        IReadOnlyList<SqlSelectItem> items,
        IReadOnlyList<SqlOrderExpr> order,
        bool distinct
    )
    {
        if (!stage.IsGrouped)
        {
            return false;
        }

        if (items.OfType<CollectionItem>().Any() && !distinct)
        {
            return true;
        }

        if (stage.GroupAlias is not { } groupAlias)
        {
            return false;
        }

        return items
                .OfType<ExpressionItem>()
                .Any(x => SqlRewriter.NeedsGroupAggregateHoisting(x.Expr, groupAlias))
            || stage.Having.Any(x => SqlRewriter.NeedsGroupAggregateHoisting(x, groupAlias))
            || order.Any(x => SqlRewriter.NeedsGroupAggregateHoisting(x.Expr, groupAlias));
    }

    // A grouped stage whose outputs, HAVING, or ORDER BY place group aggregates inside collections, subqueries, or
    // subquery-rendered wrappers (FitExpr, Decimal comparison/IN, EndsWith) seals the GROUP BY block first so every
    // group aggregate runs directly under GROUP BY and outer expressions read hoisted columns (087).
    private static SelectBlock SealGroupedBlock(
        Stage stage,
        RowSource from,
        string alias,
        IReadOnlyList<SqlSelectItem> items,
        IReadOnlyList<SqlJoin> selectionJoins,
        SelectBlock? rows,
        List<SqlOrderExpr> order,
        bool distinct,
        SqlRowLock? rowLock,
        out List<SqlOrderExpr> carriedOrder
    )
    {
        var groupAlias = stage.GroupAlias;
        var (innerItems, outerItems) = PartitionGroupedItems(items, alias, groupAlias);
        var hoistAggregates = CreateGroupAggregateHoister(groupAlias, alias, innerItems);

        HoistGroupedItems(outerItems, hoistAggregates, groupAlias);

        var (innerHaving, outerWhere) = PartitionGroupedHaving(
            stage.Having,
            hoistAggregates,
            groupAlias
        );

        var hasOuterOrder =
            groupAlias is not null
            && order.Any(x => SqlRewriter.NeedsGroupAggregateHoisting(x.Expr, groupAlias));

        // DISTINCT, outer post-aggregate WHERE, and hoisted outer ORDER BY must run before LIMIT/OFFSET.
        var pageOnOuter = distinct || outerWhere.Count > 0 || hasOuterOrder;

        carriedOrder = BuildGroupedCarriedOrder(
            order,
            innerItems,
            alias,
            hoistAggregates,
            groupAlias
        );

        var grouped = new SelectBlock(from, [.. innerItems])
        {
            Joins = [.. Join(stage.Steps, selectionJoins, stage.FilterJoins, stage.OrderJoins)],
            Where = [.. stage.Conditions],
            GroupBy = [.. stage.GroupBy],
            Having = [.. innerHaving],
            OrderBy = pageOnOuter ? [] : [.. order],
            Take = pageOnOuter ? null : stage.Take,
            Skip = pageOnOuter ? null : stage.Skip,
            Lock = rowLock,
        };

        var outer = new SelectBlock(from, [.. outerItems])
        {
            Where = [.. outerWhere],
            OrderBy = [.. carriedOrder],
            Take = pageOnOuter ? stage.Take : null,
            Skip = pageOnOuter ? stage.Skip : null,
            Distinct = distinct,
        };

        return BlockSealer.Seal(Over(rows, grouped, alias), outer, alias);
    }

    private static (
        List<ExpressionItem> InnerItems,
        List<SqlSelectItem> OuterItems
    ) PartitionGroupedItems(IReadOnlyList<SqlSelectItem> items, string alias, string? groupAlias)
    {
        var innerItems = new List<ExpressionItem>();
        var outerItems = new List<SqlSelectItem>(items.Count);

        for (var i = 0; i < items.Count; i++)
        {
            if (
                items[i] is ExpressionItem expr
                && expr.Expr is not ColumnExpr
                && (
                    groupAlias is null
                    || !SqlRewriter.NeedsGroupAggregateHoisting(expr.Expr, groupAlias)
                )
            )
            {
                var innerName = expr.Alias ?? $"__gs{i}";
                innerItems.Add(expr with { Alias = innerName });

                var exported = new ColumnExpr(
                    alias,
                    innerName,
                    StoredColumn.TypeOf(expr.Expr, expr.ValueType ?? GoodbType.String)
                );

                outerItems.Add(
                    new ExpressionItem(exported, expr.Alias) { ValueType = expr.ValueType }
                );
            }
            else
            {
                outerItems.Add(items[i]);
            }
        }

        return (innerItems, outerItems);
    }

    private static SqlRewriter CreateGroupAggregateHoister(
        string? groupAlias,
        string alias,
        List<ExpressionItem> innerItems
    ) =>
        new(
            x => x,
            replaceAggregate: aggregate =>
            {
                if (groupAlias is null || aggregate.GroupAlias != groupAlias)
                {
                    return null;
                }

                var name = ExportAggregateExpression(aggregate, innerItems);

                return new ColumnExpr(alias, name, StoredColumn.TypeOf(aggregate, aggregate.Type));
            }
        );

    private static void HoistGroupedItems(
        List<SqlSelectItem> outerItems,
        SqlRewriter hoistAggregates,
        string? groupAlias
    )
    {
        for (var i = 0; i < outerItems.Count; i++)
        {
            if (outerItems[i] is CollectionItem collection)
            {
                outerItems[i] = hoistAggregates.Rewrite(collection);
            }
            else if (
                outerItems[i] is ExpressionItem expr
                && groupAlias is not null
                && SqlRewriter.NeedsGroupAggregateHoisting(expr.Expr, groupAlias)
            )
            {
                outerItems[i] = hoistAggregates.Rewrite(expr);
            }
        }
    }

    private static (List<SqlExpr> InnerHaving, List<SqlExpr> OuterWhere) PartitionGroupedHaving(
        List<SqlExpr> having,
        SqlRewriter hoistAggregates,
        string? groupAlias
    )
    {
        var innerHaving = new List<SqlExpr>(having.Count);
        var outerWhere = new List<SqlExpr>();

        foreach (var condition in having)
        {
            if (
                groupAlias is not null
                && SqlRewriter.NeedsGroupAggregateHoisting(condition, groupAlias)
            )
            {
                outerWhere.Add(hoistAggregates.Rewrite(condition));
            }
            else
            {
                innerHaving.Add(condition);
            }
        }

        return (innerHaving, outerWhere);
    }

    private static List<SqlOrderExpr> BuildGroupedCarriedOrder(
        List<SqlOrderExpr> order,
        List<ExpressionItem> innerItems,
        string alias,
        SqlRewriter hoistAggregates,
        string? groupAlias
    )
    {
        if (groupAlias is null)
        {
            return ExportGroupedOrderKeys(order, innerItems, alias);
        }

        var carried = new List<SqlOrderExpr>(order.Count);

        for (var i = 0; i < order.Count; i++)
        {
            var term = order[i];

            if (term.Expr is ColumnExpr)
            {
                carried.Add(term);

                continue;
            }

            if (SqlRewriter.NeedsGroupAggregateHoisting(term.Expr, groupAlias))
            {
                carried.Add(hoistAggregates.Rewrite(term));

                continue;
            }

            var name = ExportOrderExpression(term, i, innerItems);

            carried.Add(
                term with
                {
                    Expr = new ColumnExpr(alias, name, StoredColumn.TypeOf(term.Expr, term.Type)),
                }
            );
        }

        return carried;
    }

    // The values that only the result reads: no condition, key or join of the page depends on them.
    private static List<SqlJoinClause> ResultOnly(Stage stage, IReadOnlyList<SqlOrderExpr> order)
    {
        var needed = new HashSet<string>(
            stage
                .Where.Concat(order.Select(x => x.Expr))
                .Concat(stage.Steps.OfType<SqlJoin>().Select(x => x.On))
                .SelectMany(SqlRewriter.Reads)
        );

        var late = new List<SqlJoinClause>();

        foreach (var compute in stage.Steps.OfType<ComputeJoin>().Reverse())
        {
            if (needed.Contains(compute.Alias))
            {
                needed.UnionWith(SqlRewriter.Reads(compute.Value));
            }
            else
            {
                late.Insert(0, compute);
            }
        }

        return late;
    }

    private static SelectBlock Over(SelectBlock? rows, SelectBlock block, string? alias) =>
        rows is null ? block : BlockSealer.Seal(rows, block, alias!);

    // The keys of this stage, then those that ordered the rows it starts from.
    private static List<SqlOrderExpr> Order(Stage stage, IReadOnlyList<SqlOrderExpr> earlier) =>
        [.. stage.OrderBy, .. earlier.Where(x => stage.OrderBy.All(k => !Equals(k.Expr, x.Expr)))];

    // Non-column ORDER BY keys of a grouped stage (such as aggregates) are exported as columns so later non-grouped
    // stages can preserve the tie-break order without repeating aggregate functions outside GROUP BY (087).
    private static List<SqlOrderExpr> ExportGroupedOrderKeys(
        List<SqlOrderExpr> stageKeys,
        List<ExpressionItem> exported,
        string alias
    )
    {
        var carried = new List<SqlOrderExpr>(stageKeys.Count);

        for (var i = 0; i < stageKeys.Count; i++)
        {
            var term = stageKeys[i];

            if (term.Expr is ColumnExpr)
            {
                carried.Add(term);

                continue;
            }

            var name = ExportOrderExpression(term, i, exported);

            carried.Add(
                term with
                {
                    Expr = new ColumnExpr(alias, name, StoredColumn.TypeOf(term.Expr, term.Type)),
                }
            );
        }

        return carried;
    }

    private static string ExportAggregateExpression(
        AggregateExpr aggregate,
        List<ExpressionItem> exported
    )
    {
        var existing = exported.FirstOrDefault(x => Equals(UnwrapGroup(x.Expr), aggregate));

        if (existing is { Alias: { } existingAlias })
        {
            return existingAlias;
        }

        var index = exported.Count;

        while (exported.Any(x => x.Alias == $"__ga{index}"))
        {
            index++;
        }

        var name = $"__ga{index}";
        exported.Add(new ExpressionItem(aggregate, name) { ValueType = aggregate.Type });

        return name;
    }

    private static SqlExpr UnwrapGroup(SqlExpr expr) =>
        expr is GroupExpr grouped ? UnwrapGroup(grouped.Inner) : expr;

    private static string ExportOrderExpression(
        SqlOrderExpr term,
        int index,
        List<ExpressionItem> exported
    )
    {
        var existing = exported.FirstOrDefault(x =>
            Equals(x.Expr, term.Expr) || (x.Expr is FitExpr fit && Equals(fit.Operand, term.Expr))
        );

        if (existing is { Alias: { } existingAlias })
        {
            return existingAlias;
        }

        var candidate = index;

        while (exported.Any(x => x.Alias == $"__go{candidate}"))
        {
            candidate++;
        }

        var name = $"__go{candidate}";
        exported.Add(new ExpressionItem(term.Expr, name) { ValueType = term.Type });

        return name;
    }

    // Each path is joined once, under its alias.
    private static List<SqlJoinClause> Join(params IEnumerable<SqlJoinClause>[] groups)
    {
        var joins = new List<SqlJoinClause>();
        var aliases = new HashSet<string>();

        foreach (var join in groups.SelectMany(x => x))
        {
            var alias = join is SqlJoin table ? table.Target.Alias! : ((ComputeJoin)join).Alias;

            if (aliases.Add(alias))
            {
                joins.Add(join);
            }
        }

        return joins;
    }

    /// <summary>
    /// Whether equal rows of a block can be told apart by nothing that orders them: rows that are equal are one, so
    /// what orders them has to be a part of them.
    /// </summary>
    public static bool OrdersByWhatIsNotSelected(SelectBlock block)
    {
        var selected = SelectedValues(block.Items);

        return block.Distinct && block.OrderBy.Any(x => !selected.Contains(x.Expr));
    }
}
