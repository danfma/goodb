using System;
using System.Collections.Generic;
using System.Linq;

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
    Func<HeldValueExpr, SqlExpr>? replaceHeld = null
)
{
    private static readonly IReadOnlyCollection<string> None = [];

    /// <summary>Whether the parentheses of the author are left out, for an expression that is compared and not written.</summary>
    public bool DropsGroups { get; init; }

    /// <summary>Whether a column without an alias is replaced too, as those of an index are.</summary>
    public bool ReplacesColumnsOfNoSource { get; init; }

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

    public SelectBlock Rewrite(SelectBlock block) => Rewrite(block, None);

    public SqlGroupExpr Rewrite(SqlGroupExpr term) => Rewrite(term, None);

    // A chain of operators is as deep as it is long, and the frame of a method has room for every case of its 'switch'
    // until the method is optimised, which it is not yet when a build starts: what a chain goes through is apart, or a
    // long one overflows the stack of the compiler.
    private SqlExpr Rewrite(SqlExpr expr, IReadOnlyCollection<string> own) =>
        expr switch
        {
            LogicalExpr x => Logical(x, own),
            ArithmeticExpr x => Arithmetic(x, own),
            BitExpr x => Bits(x, own),
            ConcatExpr x => Concatenation(x, own),
            TextFunctionExpr x => TextFunction(x, own),
            _ => RewriteAnyOther(expr, own),
        };

    private LogicalExpr Logical(LogicalExpr logical, IReadOnlyCollection<string> own) =>
        logical with
        {
            Left = Rewrite(logical.Left, own),
            Right = Rewrite(logical.Right, own),
        };

    private ArithmeticExpr Arithmetic(ArithmeticExpr arithmetic, IReadOnlyCollection<string> own) =>
        arithmetic with
        {
            Left = Rewrite(arithmetic.Left, own),
            Right = Rewrite(arithmetic.Right, own),
        };

    private BitExpr Bits(BitExpr bits, IReadOnlyCollection<string> own) =>
        bits with
        {
            Left = Rewrite(bits.Left, own),
            Right = Rewrite(bits.Right, own),
        };

    private ConcatExpr Concatenation(ConcatExpr concat, IReadOnlyCollection<string> own) =>
        concat with
        {
            Left = Rewrite(concat.Left, own),
            Right = Rewrite(concat.Right, own),
        };

    private TextFunctionExpr TextFunction(
        TextFunctionExpr function,
        IReadOnlyCollection<string> own
    ) =>
        function with
        {
            Text = Rewrite(function.Text, own),
            Argument = function.Argument is null ? null : Rewrite(function.Argument, own),
        };

    private SqlExpr RewriteAnyOther(SqlExpr expr, IReadOnlyCollection<string> own)
    {
        SqlExpr Next(SqlExpr x) => Rewrite(x, own);

        return expr switch
        {
            ColumnExpr { Alias: null } c => ReplacesColumnsOfNoSource ? replace(c) : c,
            ColumnExpr c => own.Contains(c.Alias!) ? c : replace(c),
            ComparisonExpr c => c with { Left = Next(c.Left), Right = Next(c.Right) },
            RowComparisonExpr r => r with
            {
                Pairs =
                [
                    .. r.Pairs.Select(x => x with { Left = Next(x.Left), Right = Next(x.Right) }),
                ],
            },
            ComparedWholeExpr c => c with { Operand = Next(c.Operand) },
            NotExpr n => n with { Operand = Next(n.Operand) },
            ConditionalExpr c => c with { Condition = Next(c.Condition) },
            AnyOfExpr x => new AnyOfExpr([.. x.Conditions.Select(Next)]),
            InExpr x => x with { Operand = Next(x.Operand), Items = [.. x.Items.Select(Next)] },
            InListExpr x => x with
            {
                Operand = Next(x.Operand),
                List = Next(x.List) is ParamExpr list ? list : x.List,
            },
            ExistsExpr x => Exists(x, own),
            GroupExpr g => DropsGroups ? Next(g.Inner) : g with { Inner = Next(g.Inner) },
            IsNullExpr n => n with { Operand = Next(n.Operand) },
            SameKeyValueExpr s => s with { Value = Next(s.Value) },
            NegateExpr n => n with { Operand = Next(n.Operand) },
            ComplementExpr c => c with { Operand = Next(c.Operand) },
            CastExpr c => c with { Operand = Next(c.Operand) },
            TextCastExpr c => c with { Operand = Next(c.Operand) },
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
            MomentPartExpr m => m with { Moment = Next(m.Moment) },
            InZoneExpr z => z with { Instant = Next(z.Instant), Zone = Next(z.Zone) },
            InstantOfPlaceExpr i => i with
            {
                Day = Next(i.Day),
                Time = Next(i.Time),
                Zone = Next(i.Zone),
            },
            UtcMidnightExpr m => m with { Day = Next(m.Day) },
            LikeExpr l => l with { Text = Next(l.Text) },
            CaseExpr c => new CaseExpr(Next(c.Condition), Next(c.Then), Next(c.Otherwise)),
            CoalesceExpr c => c with { Value = Next(c.Value), Fallback = Next(c.Fallback) },
            DatabaseCallExpr c => c with { Arguments = [.. c.Arguments.Select(Next)] },
            GuardedExpr g => new GuardedExpr(
                new EquatableArray<SqlExpr>([.. g.Guards.Select(Next)]),
                Next(g.Value)
            ),
            ScalarExpr x => x with { Block = Rewrite(x.Block, own) },
            ExistsBlockExpr x => x with { Block = Rewrite(x.Block, own) },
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
            PackedRowsExpr p => new PackedRowsExpr([.. p.Columns.Select(x => (ColumnExpr)Next(x))]),
            ReadsRowExpr r => new ReadsRowExpr((ColumnExpr)Next(r.Column)),
            RowNumberExpr r => r with
            {
                OrderBy = [.. r.OrderBy.Select(x => Rewrite(x, own))],
                PartitionBy = [.. r.PartitionBy.Select(x => Rewrite(x, own))],
            },
            WithinFirstExpr w => w with { Place = Next(w.Place) },
            RowValueExpr r => replaceRow is not null ? replaceRow(r) : r,
            ParamExpr p => replaceParam is not null ? replaceParam(p) : p,
            HeldValueExpr h => replaceHeld is not null ? replaceHeld(h) : h,
            CheckConditionExpr
            or FilledExpr
            or NextPositionExpr
            or LiteralExpr
            or WrittenValueExpr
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
                PerRowOf = [.. x.PerRowOf.Select(y => (ColumnExpr)Rewrite(y, own))],
                PerRowAround = [.. x.PerRowAround.Select(y => (ColumnExpr)Rewrite(y, own))],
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
            Held = [.. block.Held.Select(x => x with { Block = Rewrite(x.Block, own) })],
            // A source sees none of the joins beside it; it adds what it defines itself.
            From = block.From switch
            {
                BlockSource source => source with { Block = Rewrite(source.Block, own) },
                PackedSource packed => packed with
                {
                    Value = (ColumnExpr)Rewrite(packed.Value, own),
                },
                CombinedSource combined => combined with
                {
                    Blocks = [.. combined.Blocks.Select(x => Rewrite(x, own))],
                },
                _ => block.From,
            },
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
}
