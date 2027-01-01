using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>The clauses that apply before one page: what a clause after it applies to is that page.</summary>
/// <param name="number">How many stages are before it.</param>
internal sealed class Stage(int number)
{
    /// <summary>
    /// The alias of what is only checked and would be computed once here (103). No statement has it.
    /// </summary>
    public string StandIn { get; } = "$none" + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>The aliases of the rows that only an unused <c>let</c> reaches here, which are not joined (103).</summary>
    public HashSet<string> Unjoined { get; } = [];

    /// <summary>The columns that tell apart the rows that each <c>join</c> adds.</summary>
    public List<ColumnExpr> JoinedKeys { get; } = [];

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

    /// <summary>What the page of this stage begins after (122), or null where it begins with the first row.</summary>
    public PagePosition? Position { get; set; }

    /// <summary>Whether the position was judged, and its conditions, where it is right, are among <see cref="Where"/>.</summary>
    public bool IsPositionJudged { get; set; }

    public SqlLimit? Take { get; set; }

    public SqlLimit? Skip { get; set; }

    /// <summary>The alias introduced by <c>group … into &lt;name&gt;</c> in this stage, if grouped (087).</summary>
    public string? GroupAlias { get; set; }

    /// <summary>Whether this stage has been closed into a derived source by a page boundary (087).</summary>
    public bool IsClosed { get; set; }

    /// <summary>Whether a <c>join</c> may give a row of the source more than once.</summary>
    public bool MayRepeatRows => JoinedRows.Count > 0;

    /// <summary>The rows that each <c>join</c> adds.</summary>
    public List<ReadRow> JoinedRows { get; } = [];

    /// <summary>The aliases of the rows of <c>join</c> that the path of a reference leads to (120).</summary>
    public HashSet<string> Followed { get; } = [];

    /// <summary>What <c>pick</c> numbers the rows of this stage by, for the next one to keep the first (094).</summary>
    public PickedPlace? Pick { get; set; }

    public bool IsPaged => Take is not null || Skip is not null;

    public bool IsGrouped => GroupBy.Count > 0;

    /// <summary>The conditions as a block has them, all of which apply.</summary>
    public IReadOnlyList<SqlExpr> Conditions =>
        SharedPartGuards.WithoutNeedless(Where, AfterComputed());

    /// <summary>The keys of its own <c>order by</c>, as its conditions leave them.</summary>
    public IReadOnlyList<SqlOrderExpr> Keys => PresentKeys.Judged(OrderBy, Where.Concat(Having));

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

    /// <summary>Restores <see cref="Exports"/> to <paramref name="count"/> during speculative rollback (087).</summary>
    public void TruncateExports(int count) => Exports.RemoveRange(count, Exports.Count - count);

    /// <summary>Appends <paramref name="joins"/> to <see cref="FilterJoins"/> (087).</summary>
    public void AppendFilterJoins(IReadOnlyList<SqlJoin> joins) => FilterJoins.AddRange(joins);

    /// <summary>Restores <see cref="FilterJoins"/> to <paramref name="count"/> during speculative rollback (087).</summary>
    public void TruncateFilterJoins(int count) =>
        FilterJoins.RemoveRange(count, FilterJoins.Count - count);

    /// <summary>Whether <paramref name="columnName"/> names an expression exported by this stage.</summary>
    public bool HasExportedColumn(string columnName) => Exports.Any(x => x.Alias == columnName);
}

/// <summary>The number of a row among those of its key, which a stage gives its rows for <c>pick</c> (094).</summary>
/// <param name="Keys">What the rows are numbered apart by.</param>
/// <param name="Column">The name of the column that holds the number.</param>
internal sealed record PickedPlace(EquatableArray<SqlGroupExpr> Keys, string Column);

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

    /// <summary>The locks on the rows (059, 121), which go to the block that chooses them.</summary>
    public EquatableArray<SqlRowLock> Locks { get; init; }
}

/// <summary>Puts the stages of a query together as blocks, each the source of the next one (026).</summary>
internal sealed class QueryStages
{
    private static readonly SqlRewriter WithoutGroups = new(x => x) { DropsGroups = true };

    private readonly List<Stage> _closed = [];

    public Stage Current { get; private set; } = new(number: 0);

    /// <summary>
    /// The order the source has of its own, which leaves no two rows equal: that of a <c>List</c> (030). The keys of
    /// every stage go before it.
    /// </summary>
    public IReadOnlyList<SqlOrderExpr> SourceOrder { get; set; } = [];

    /// <summary>Whether any stage so far carries an explicit <c>order by</c> clause.</summary>
    public bool HasOrder => InOrder.Any(x => x.OrderBy.Count > 0);

    /// <summary>Whether any stage so far makes groups: the rows are then no rows of a table, and have no column of one.</summary>
    public bool HasGroup => InOrder.Any(x => x.IsGrouped);

    /// <summary>The stages so far, the first one first.</summary>
    public IEnumerable<Stage> InOrder => _closed.Append(Current);

    /// <summary>The columns that tell the rows of the current stage apart: the keys of the groups, once there are any.</summary>
    /// <param name="source">Those of the rows of the source.</param>
    public EquatableArray<ColumnExpr> KeyOfTheRows(IEnumerable<ColumnExpr> source) =>
        [
            .. InOrder
                .Aggregate(
                    source,
                    (keys, stage) =>
                        stage.IsGrouped
                            ? stage.GroupBy.Select(x => x.Expr).OfType<ColumnExpr>()
                            : keys.Concat(stage.JoinedKeys)
                )
                .Distinct(),
        ];

    /// <summary>Whether the alias is that of a row that is joined, or of a value that is computed.</summary>
    public bool Has(string alias) =>
        InOrder.Any(x =>
            x.JoinedKeys.Any(key => key.Alias == alias) || x.Steps.Any(y => AliasOf(y) == alias)
        );

    /// <summary>
    /// The aliases that what has <paramref name="alias"/> is made from: a computed value, or a row that a reference leads
    /// to. Null where it is a row of its own, or is not of any stage so far (103).
    /// </summary>
    public IEnumerable<string>? Behind(string alias) =>
        InOrder.Any(x => x.JoinedKeys.Any(key => key.Alias == alias))
            ? null
            : InOrder.SelectMany(x => x.Steps).FirstOrDefault(x => AliasOf(x) == alias) switch
            {
                ComputeJoin x => SqlRewriter
                    .Reads(x.Value)
                    .Concat(x.PerRowOf.Concat(x.PerRowAround).Select(key => key.Alias!)),
                SqlJoin x => SqlRewriter.Reads(x.On).Where(read => read != alias),
                _ => null,
            };

    public static string AliasOf(SqlJoinClause step) =>
        step is SqlJoin join ? join.Target.Alias! : ((ComputeJoin)step).Alias;

    /// <summary>Makes what was read so far the source of what follows.</summary>
    public void Close()
    {
        Current.IsClosed = true;
        _closed.Add(Current);
        Current = new Stage(_closed.Count);
    }

    /// <summary>
    /// Makes the first rows of each key the source of what follows (094). They are chosen in the order of the stages so
    /// far, which is known when the stages are put together.
    /// </summary>
    public void Pick(IEnumerable<SqlGroupExpr> keys, SqlLimit count, string alias)
    {
        var place = new PickedPlace(
            [.. keys],
            "__pick" + _closed.Count.ToString(CultureInfo.InvariantCulture)
        );

        Current.Pick = place;
        Close();

        Current.Where.Add(
            new WithinFirstExpr(
                new ColumnExpr(alias, place.Column, StoredType.Plain(GoodbType.Long)),
                count
            )
        );
    }

    /// <summary>The aliases of <see cref="ComputeJoin"/> steps introduced in stages strictly after <paramref name="stage"/>.</summary>
    public HashSet<string> ComputedAliasesAfter(Stage stage)
    {
        var seen = false;
        var aliases = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var candidate in InOrder)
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
        var rows = AssembleClosedStages(from, alias, out var keys);
        var order = Order(Current, keys);

        if (selection.Distinct)
        {
            order = OrderOfDistinct(order, selection);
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
            GroupAlias = Current.GroupAlias,
            Having = [.. Current.Having],
            OrderBy = [.. order],
            Take = Current.Take,
            Skip = Current.Skip,
            Distinct = selection.Distinct,
            Locks = selection.Locks,
            // A row that a join gives twice has one place in the order of the source and two among the rows.
            IsOrderTotal = SourceOrder.Count > 0 && !InOrder.Any(x => x.MayRepeatRows),
        };

        if (
            alias is not null
            && GroupedBlockSealer.NeedsSeal(block, sealCollections: true, SqlInspect.IsSubqueryNode)
        )
        {
            return GroupedBlockSealer.SealStage(block, alias, rows, out _);
        }

        return Over(rows, block, alias);
    }

    private SelectBlock? AssembleClosedStages(
        RowSource from,
        string? alias,
        out List<SqlOrderExpr> keys
    )
    {
        var rows = (SelectBlock?)null;
        var isPicked = _closed.Any(x => x.Pick is not null);
        keys = [.. SourceOrder];

        foreach (var stage in _closed)
        {
            var stageKeys = Order(stage, keys);
            var stageJoins = Join(stage.Steps, stage.FilterJoins, stage.OrderJoins);

            var part = new SelectBlock(from, [.. stage.Exports, .. Place(stage, stageKeys)])
            {
                Joins = [.. stageJoins],
                Where = [.. stage.Conditions],
                GroupBy = [.. stage.GroupBy],
                GroupAlias = stage.GroupAlias,
                Having = [.. stage.Having],
                OrderBy = [.. stageKeys],
                Take = stage.Take,
                Skip = stage.Skip,
            };

            if (
                alias is not null
                && GroupedBlockSealer.NeedsSeal(
                    part,
                    sealCollections: true,
                    SqlInspect.IsSubqueryNode
                )
            )
            {
                rows = GroupedBlockSealer.SealStage(part, alias, rows, out keys);
            }
            else if (stage.IsGrouped && alias is not null)
            {
                var exported = new List<ExpressionItem>(stage.Exports);
                keys = GroupedBlockSealer.ExportOrderKeys(stageKeys, exported, alias);
                rows = Over(rows, part with { Items = [.. exported] }, alias);
            }
            else
            {
                keys = stageKeys;
                rows = Over(rows, part, alias);
            }

            // The rows that 'pick' numbers, and the groups before it, need no order there: the keys go to the blocks around.
            if (!stage.IsPaged && isPicked)
            {
                rows = CollectionPlanner.Unordered(rows);
            }
        }

        return rows;
    }

    private static IEnumerable<ExpressionItem> Place(Stage stage, List<SqlOrderExpr> order) =>
        stage.Pick is { } pick
            ?
            [
                new ExpressionItem(
                    new RowNumberExpr([.. order]) { PartitionBy = pick.Keys },
                    pick.Column
                ),
            ]
            : [];

    // Equal rows of a distinct result are one, so only what it selects can order it. A key that chose an earlier page
    // and is not selected says nothing of the result where it has keys of its own. A key is written as it is selected.
    private List<SqlOrderExpr> OrderOfDistinct(List<SqlOrderExpr> order, Selection selection)
    {
        var computed = InOrder
            .SelectMany(x => x.Steps)
            .OfType<ComputeJoin>()
            .ToDictionary(x => x.Alias, x => x.Value);

        var followed = Current
            .Steps.OfType<SqlJoin>()
            .Where(x => x.Target.Alias is { } alias && Current.Followed.Contains(alias));

        var held = HeldKeys(selection.Joins.Concat<SqlJoinClause>(followed));
        var selected = SelectedValues(selection.Items).ToLookup(x => Meaning(x, computed, held));
        var ownKeys = Current.Keys;

        return
        [
            .. order
                .Where(x => !SourceOrder.Any(source => ReferenceEquals(source, x)))
                .Select(x =>
                    (Key: x, Value: selected[Meaning(x.Expr, computed, held)].FirstOrDefault())
                )
                .Where(x => x.Value is not null || ownKeys.Count == 0 || ownKeys.Contains(x.Key))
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
            Locks = selection.Locks,
        };

        // What is read of a row that is locked comes from the page, as the lock found it: a join of its own would read it
        // as it was when the statement started.
        var locked = new HashSet<string>(selection.Locks.SelectMany(x => x.Aliases));

        var outer = new SelectBlock(from, [.. selection.Items])
        {
            // Last, as a late value can read the joins before it.
            Joins =
            [
                .. Join(selection.Joins, Current.OrderJoins, late)
                    .Where(x => !locked.Contains(AliasOf(x))),
            ],
            OrderBy = [.. order],
        };

        return BlockSealer.Seal(Over(rows, page, alias), outer, alias);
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
    private static List<SqlOrderExpr> Order(Stage stage, IReadOnlyList<SqlOrderExpr> earlier)
    {
        var keys = stage.Keys;

        return [.. keys, .. earlier.Where(x => keys.All(k => !Equals(k.Expr, x.Expr)))];
    }

    // Each path is joined once, under its alias.
    private static List<SqlJoinClause> Join(params IEnumerable<SqlJoinClause>[] groups)
    {
        var joins = new List<SqlJoinClause>();
        var aliases = new HashSet<string>();

        foreach (var join in groups.SelectMany(x => x))
        {
            if (aliases.Add(AliasOf(join)))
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
