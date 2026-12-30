using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// Replaces the columns an expression or a block reads from around it. A column of a source that a nested block
/// defines is that block's own, and stays.
/// </summary>
internal sealed class SqlRewriter(
    Func<ColumnExpr, SqlExpr> replace,
    Func<RowValueExpr, SqlExpr>? replaceRow = null,
    Func<ParamExpr, SqlExpr>? replaceParam = null,
    Func<AggregateExpr, SqlExpr?>? replaceAggregate = null,
    Action<SqlExpr>? inspect = null
)
{
    private static readonly IReadOnlyCollection<string> None = [];

    /// <summary>Whether the parentheses of the author are left out, for an expression that is compared and not written.</summary>
    public bool DropsGroups { get; init; }

    /// <summary>Whether nested subqueries are inspected at the outer node without descending into their inner blocks.</summary>
    public bool SkipsSubqueries { get; init; }

    /// <summary>The aliases of the columns an expression reads and does not define itself.</summary>
    public static IReadOnlyList<string> Reads(SqlExpr expr)
    {
        var aliases = new List<string>();

        new SqlRewriter(x =>
        {
            if (x.Alias is { } alias)
            {
                aliases.Add(alias);
            }

            return x;
        }).Rewrite(expr);

        return aliases;
    }

    public SqlExpr Rewrite(SqlExpr expr) => Rewrite(expr, None);

    public SqlSelectItem Rewrite(SqlSelectItem item) => Rewrite(item, None);

    public SqlJoinClause Rewrite(SqlJoinClause join) => Rewrite(join, None);

    public SqlOrderExpr Rewrite(SqlOrderExpr term) => Rewrite(term, None);

    public SqlGroupExpr Rewrite(SqlGroupExpr term) => Rewrite(term, None);

    private SqlExpr Rewrite(SqlExpr expr, IReadOnlyCollection<string> own)
    {
        inspect?.Invoke(expr);

        SqlExpr Next(SqlExpr x) => Rewrite(x, own);

        return expr switch
        {
            ColumnExpr c => c.Alias is null || own.Contains(c.Alias) ? c : replace(c),
            ComparisonExpr c => c with { Left = Next(c.Left), Right = Next(c.Right) },
            ComparedWholeExpr c => c with { Operand = Next(c.Operand) },
            LogicalExpr l => l with { Left = Next(l.Left), Right = Next(l.Right) },
            NotExpr n => n with { Operand = Next(n.Operand) },
            ConditionalExpr c => c with { Condition = Next(c.Condition) },
            InExpr x => x with { Operand = Next(x.Operand), Items = [.. x.Items.Select(Next)] },
            InListExpr x => x with
            {
                Operand = Next(x.Operand),
                List = Next(x.List) is ParamExpr list ? list : x.List,
            },
            ExistsExpr x => SkipsSubqueries ? x : Exists(x, own),
            GroupExpr g => DropsGroups ? Next(g.Inner) : g with { Inner = Next(g.Inner) },
            IsNullExpr n => n with { Operand = Next(n.Operand) },
            ArithmeticExpr a => a with { Left = Next(a.Left), Right = Next(a.Right) },
            NegateExpr n => n with { Operand = Next(n.Operand) },
            BitExpr b => b with { Left = Next(b.Left), Right = Next(b.Right) },
            ComplementExpr c => c with { Operand = Next(c.Operand) },
            CastExpr c => c with { Operand = Next(c.Operand) },
            CollectionTextExpr c => c with { Operand = Next(c.Operand) },
            MapItemExpr c => c with { Map = Next(c.Map), Key = Next(c.Key) },
            JsonValueExpr c => c with { Document = Next(c.Document) },
            KeyTextExpr c => c with { Value = Next(c.Value) },
            CollectionQuestionExpr c => c with
            {
                Column = Next(c.Column),
                Sought = c.Sought is null ? null : Next(c.Sought),
            },
            CollectionChangeExpr c => c with
            {
                Column = Next(c.Column),
                Operand = Next(c.Operand),
                Value = c.Value is null ? null : Next(c.Value),
            },
            FitExpr f => f with { Operand = Next(f.Operand) },
            ByteRangeExpr b => b with { Operand = Next(b.Operand) },
            ConcatExpr c => c with { Left = Next(c.Left), Right = Next(c.Right) },
            TextFunctionExpr t => t with
            {
                Text = Next(t.Text),
                Argument = t.Argument is null ? null : Next(t.Argument),
            },
            LikeExpr l => l with { Text = Next(l.Text) },
            CaseExpr c => new CaseExpr(Next(c.Condition), Next(c.Then), Next(c.Otherwise)),
            CoalesceExpr c => c with { Value = Next(c.Value), Fallback = Next(c.Fallback) },
            DatabaseCallExpr c => c with { Arguments = [.. c.Arguments.Select(Next)] },
            GuardedExpr g => new GuardedExpr(
                new EquatableArray<SqlExpr>([.. g.Guards.Select(Next)]),
                Next(g.Value)
            ),
            ScalarExpr x => SkipsSubqueries ? x : x with { Block = Rewrite(x.Block, own) },
            ExistsBlockExpr x => SkipsSubqueries ? x : x with { Block = Rewrite(x.Block, own) },
            AggregateExpr a when replaceAggregate?.Invoke(a) is { } replaced => replaced,
            AggregateExpr a => a with
            {
                Value = a.Value is null ? null : Next(a.Value),
                Filter = a.Filter is null ? null : Next(a.Filter),
                DistinctParts =
                    a.DistinctParts.Count == 0
                        ? a.DistinctParts
                        : [.. a.DistinctParts.Select(x => x with { Expr = Next(x.Expr) })],
            },
            NotTrueExpr n => n with { Condition = Next(n.Condition) },
            RowNumberExpr r => r with { OrderBy = [.. r.OrderBy.Select(x => Rewrite(x, own))] },
            RowValueExpr r => replaceRow is not null ? replaceRow(r) : r,
            ParamExpr p => replaceParam is not null ? replaceParam(p) : p,
            CheckConditionExpr
            or FilledExpr
            or NextPositionExpr
            or LiteralExpr
            or InstantExpr
            or WallClockExpr
            or DateExpr
            or TimeExpr
            or NowExpr
            or SessionExpr
            or NullExpr
            or OneExpr => expr,
            _ => throw new NotSupportedException($"Unknown expression: {expr.GetType().Name}"),
        };
    }

    private SqlSelectItem Rewrite(SqlSelectItem item, IReadOnlyCollection<string> own) =>
        item switch
        {
            ExpressionItem x => x with { Expr = Rewrite(x.Expr, own) },
            CollectionItem x => new CollectionItem(Rewrite(x.Rows, own), x.Alias),
            _ => throw new NotSupportedException($"Unknown select item: {item.GetType().Name}"),
        };

    private SqlJoinClause Rewrite(SqlJoinClause join, IReadOnlyCollection<string> own) =>
        join switch
        {
            SqlJoin x => x with { On = Rewrite(x.On, own) },
            ComputeJoin x => x with
            {
                Value = Rewrite(x.Value, own),
                After = [.. x.After.Select(y => Rewrite(y, own))],
            },
            _ => throw new NotSupportedException($"Unknown join: {join.GetType().Name}"),
        };

    private SqlOrderExpr Rewrite(SqlOrderExpr term, IReadOnlyCollection<string> own) =>
        term with
        {
            Expr = Rewrite(term.Expr, own),
        };

    private SqlGroupExpr Rewrite(SqlGroupExpr term, IReadOnlyCollection<string> own) =>
        term with
        {
            Expr = Rewrite(term.Expr, own),
        };

    private SelectBlock Rewrite(SelectBlock block, IReadOnlyCollection<string> own)
    {
        IReadOnlyCollection<string> inside = [.. own.Concat(BlockSealer.Defines(block))];

        return block with
        {
            // A source sees none of the joins beside it; it adds what it defines itself.
            From = block.From is BlockSource source
                ? source with
                {
                    Block = Rewrite(source.Block, own),
                }
                : block.From,
            Items = [.. block.Items.Select(x => Rewrite(x, inside))],
            Joins = [.. block.Joins.Select(x => Rewrite(x, inside))],
            Where = [.. block.Where.Select(x => Rewrite(x, inside))],
            GroupBy = [.. block.GroupBy.Select(x => Rewrite(x, inside))],
            Having = [.. block.Having.Select(x => Rewrite(x, inside))],
            OrderBy = [.. block.OrderBy.Select(x => Rewrite(x, inside))],
        };
    }

    private ExistsExpr Exists(ExistsExpr exists, IReadOnlyCollection<string> own)
    {
        IReadOnlyCollection<string> inside =
        [
            .. own,
            .. exists.Joins.OfType<SqlJoin>().Select(x => x.Target.Alias!),
        ];

        return new ExistsExpr(
            [.. exists.Joins.Select(x => Rewrite(x, inside))],
            [.. exists.Conditions.Select(x => Rewrite(x, inside))]
        );
    }

    /// <summary>Whether any node in <paramref name="expr"/> matches <paramref name="predicate"/>.</summary>
    public static bool Any(SqlExpr expr, Func<SqlExpr, bool> predicate, bool skipsSubqueries = true)
    {
        var found = false;

        new SqlRewriter(
            x => x,
            inspect: x =>
            {
                if (!found && predicate(x))
                {
                    found = true;
                }
            }
        )
        {
            SkipsSubqueries = skipsSubqueries,
        }.Rewrite(expr);

        return found;
    }

    /// <summary>Whether <paramref name="expr"/> contains an <see cref="AggregateExpr"/> outside nested subqueries.</summary>
    public static bool ContainsAggregate(SqlExpr expr) => Any(expr, static x => x is AggregateExpr);

    /// <summary>Whether <paramref name="expr"/> contains a scalar or existence subquery.</summary>
    public static bool ContainsSubquery(SqlExpr expr) =>
        Any(expr, static x => x is ScalarExpr or ExistsBlockExpr or ExistsExpr);

    /// <summary>
    /// Whether <paramref name="expr"/> contains a subquery that reads an aggregate over <paramref name="groupAlias"/> (087).
    /// </summary>
    public static bool HasSubqueryReadingGroupAggregate(SqlExpr expr, string groupAlias) =>
        Any(
            expr,
            node =>
                node is ScalarExpr or ExistsBlockExpr or ExistsExpr
                && Any(
                    node,
                    inner => inner is AggregateExpr agg && agg.GroupAlias == groupAlias,
                    skipsSubqueries: false
                ),
            skipsSubqueries: false
        );

    /// <summary>
    /// Whether <paramref name="expr"/> places an aggregate over <paramref name="groupAlias"/> inside a subquery or
    /// an expression rendered as a subquery on PostgreSQL or SQLite (<see cref="FitExpr"/>, Decimal comparison/<c>IN</c>,
    /// or <see cref="TextFunction.EndsWith"/>), so the aggregate must be hoisted to the grouped block (087).
    /// </summary>
    public static bool NeedsGroupAggregateHoisting(SqlExpr expr, string groupAlias) =>
        Any(
            expr,
            node =>
                RendersSubquery(node)
                && Any(
                    node,
                    inner => inner is AggregateExpr agg && agg.GroupAlias == groupAlias,
                    skipsSubqueries: false
                ),
            skipsSubqueries: false
        );

    private static bool RendersSubquery(SqlExpr node) =>
        node switch
        {
            ScalarExpr or ExistsBlockExpr or ExistsExpr or FitExpr => true,
            ComparisonExpr c => c.Type == GoodbType.Decimal,
            InExpr x => x.Type == GoodbType.Decimal,
            InListExpr x => x.Type == GoodbType.Decimal,
            TextFunctionExpr t => t.Function == TextFunction.EndsWith,
            _ => false,
        };
}
