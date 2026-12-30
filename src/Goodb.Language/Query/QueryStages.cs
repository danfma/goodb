using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <summary>The clauses that apply before one page: what a clause after it applies to is that page.</summary>
internal sealed class Stage
{
    /// <summary>The joins of <c>join</c> and <c>let</c>, with what they need, in the order they are read.</summary>
    public List<SqlJoinClause> Steps { get; } = [];

    public List<SqlExpr> Where { get; } = [];

    public List<SqlJoin> FilterJoins { get; set; } = [];

    public List<SqlOrderExpr> OrderBy { get; } = [];

    public List<SqlJoin> OrderJoins { get; set; } = [];

    public SqlLimit? Take { get; set; }

    public SqlLimit? Skip { get; set; }

    /// <summary>Whether a <c>join</c> may give a row of the source more than once.</summary>
    public bool MayRepeatRows { get; set; }

    public bool IsPaged => Take is not null || Skip is not null;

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
        _closed.Add(Current);
        Current = new Stage();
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
            keys = Order(stage, keys);

            var part = new SelectBlock(from, [])
            {
                Joins = [.. Join(stage.Steps, stage.FilterJoins, stage.OrderJoins)],
                Where = [.. stage.Conditions],
                OrderBy = [.. keys],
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

        if (Current.IsPaged && selection.ReadsChildren && !selection.Distinct)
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

        var page = new SelectBlock(from, [.. selection.RootItems])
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
