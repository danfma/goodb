using System;
using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// Read-only, short-circuiting predicates over SQL IR trees without allocating rewritten nodes (087).
/// </summary>
internal static class SqlInspect
{
    /// <summary>Whether <paramref name="node"/> is a dialect-neutral SQL subquery expression.</summary>
    public static bool IsSubqueryNode(SqlExpr node) =>
        node is ScalarExpr or ExistsBlockExpr or ExistsExpr;

    /// <summary>Whether any node in <paramref name="expr"/> satisfies <paramref name="predicate"/>.</summary>
    public static bool Any(
        SqlExpr expr,
        Func<SqlExpr, bool> predicate,
        bool skipsSubqueries = true
    ) => Walk(expr, false, (x, below) => (predicate(x), below), skipsSubqueries);

    /// <summary>Whether <paramref name="expr"/> contains an <see cref="AggregateExpr"/> outside nested subqueries.</summary>
    public static bool ContainsAggregate(SqlExpr expr) => Any(expr, static x => x is AggregateExpr);

    /// <summary>Whether <paramref name="expr"/> contains a scalar or existence subquery.</summary>
    public static bool ContainsSubquery(SqlExpr expr) => Any(expr, IsSubqueryNode);

    /// <summary>
    /// Whether <paramref name="expr"/> costs again what it cost, each time that it is computed: it runs a query, or calls a
    /// function of the database, which may read a table (#384).
    /// </summary>
    public static bool RunsAgain(SqlExpr expr) =>
        Any(expr, static x => x is DatabaseCallExpr || IsSubqueryNode(x));

    /// <summary>Whether what is computed for <paramref name="value"/> contains such a subquery (112).</summary>
    public static bool ContainsSubquery(SqlValue value) =>
        value switch
        {
            ComputedValue x => ContainsSubquery(x.Expr),
            SharedPartValue x => ContainsSubquery(x.Value)
                || x.Tests.Any(t => ContainsSubquery(t.Claimed) || ContainsSubquery(t.Held)),
            ParamValue or FilledValue => false,
            // It reads its own table in a query.
            NextPositionValue => true,
            _ => throw new System.NotSupportedException(
                $"Unsupported value for a subquery: {value.GetType().Name}"
            ),
        };

    /// <summary>
    /// Whether <paramref name="expr"/> contains a dialect-neutral subquery that reads an aggregate over
    /// <paramref name="groupAlias"/> (087).
    /// </summary>
    public static bool HasSubqueryReadingGroupAggregate(SqlExpr expr, string groupAlias) =>
        HasWrappedGroupAggregate(expr, groupAlias, IsSubqueryNode);

    /// <summary>
    /// Whether <paramref name="expr"/> places an <see cref="AggregateExpr"/> targeting <paramref name="groupAlias"/>
    /// inside any node matched by <paramref name="wrapsInSubquery"/> (087).
    /// </summary>
    public static bool HasWrappedGroupAggregate(
        SqlExpr expr,
        string groupAlias,
        Func<SqlExpr, bool> wrapsInSubquery
    ) =>
        Walk(
            expr,
            false,
            (x, isInside) =>
                (
                    isInside && x is AggregateExpr aggregate && aggregate.GroupAlias == groupAlias,
                    isInside || wrapsInSubquery(x)
                ),
            skipsSubqueries: false
        );

    /// <summary>
    /// Whether <paramref name="expr"/> may be another value each time it is computed (103): what a function of the
    /// database gives is known by the database alone where it has no <c>@pure</c> (111), and so are the rows that a query
    /// reads first.
    /// </summary>
    public static bool MayChange(SqlExpr expr) =>
        Any(expr, static x => IsImpure(x) || IsSubqueryNode(x));

    /// <summary>Whether <paramref name="expr"/> calls a function of the database, itself or in a query inside it.</summary>
    public static bool CallsDatabase(SqlExpr expr) =>
        Any(expr, static x => x is DatabaseCallExpr, skipsSubqueries: false);

    /// <summary>
    /// Whether <paramref name="expr"/> calls a function of the database that has no <c>@pure</c> (111), itself or in a query
    /// inside it.
    /// </summary>
    public static bool CallsImpure(SqlExpr expr) => Any(expr, IsImpure, skipsSubqueries: false);

    /// <summary>
    /// Whether <paramref name="expr"/> computes something from a value that the statement holds (107), and is more than that
    /// value. Under a policy PostgreSQL searches no index by it, while it does by a held value that is read as it is (#406).
    /// </summary>
    public static bool ComputesFromHeld(SqlExpr expr) =>
        expr switch
        {
            GroupExpr group => ComputesFromHeld(group.Inner),
            HeldValueExpr => false,
            _ => Any(expr, static x => x is HeldValueExpr),
        };

    /// <summary>
    /// The functions whose <c>@pure</c> would make <paramref name="expr"/> the same value each time (111); none where it also
    /// reads rows.
    /// </summary>
    public static IReadOnlyList<string> KeptByPure(SqlExpr expr)
    {
        var names = new List<string>();

        var readsRows = Any(
            expr,
            x =>
            {
                if (x is DatabaseCallExpr { Function: { IsPure: false } function })
                {
                    names.Add(function.Name);
                }

                return IsSubqueryNode(x);
            }
        );

        return readsRows ? [] : [.. names.Distinct()];
    }

    private static bool IsImpure(SqlExpr expr) =>
        expr is DatabaseCallExpr { Function.IsPure: false };

    /// <summary>
    /// Whether <paramref name="expr"/> is made of more than <paramref name="parts"/>, or has more than
    /// <paramref name="levels"/> of them inside one another. It looks no further than that.
    /// </summary>
    public static bool Exceeds(SqlExpr expr, int parts, int levels)
    {
        var left = parts;

        return Walk(
            expr,
            levels,
            (_, below) => (--left < 0 || below == 0, below - 1),
            skipsSubqueries: false
        );
    }

    /// <summary>
    /// Whether <paramref name="judge"/> finds what it looks for in <paramref name="expr"/> or below it, each node before its
    /// children and these from left to right. It is given what it said of the node above, which is
    /// <paramref name="state"/> for the first.
    /// </summary>
    /// <remarks>
    /// What is left to visit is in a list, and not in the stack of the compiler: a chain of operators is as deep as it is
    /// long (issue 392).
    /// </remarks>
    private static bool Walk<TState>(
        SqlExpr expr,
        TState state,
        Func<SqlExpr, TState, (bool IsFound, TState Below)> judge,
        bool skipsSubqueries
    )
    {
        var pending = new List<(SqlExpr Expr, TState State)> { (expr, state) };
        var below = state;

        // It stops at no child, so that all of them are added, each with what was said last of the node above, in 'below'.
        var add = (SqlExpr child) =>
        {
            pending.Add((child, below));

            return false;
        };

        while (pending.Count > 0)
        {
            var last = pending.Count - 1;
            var next = pending[last];
            pending.RemoveAt(last);

            var judged = judge(next.Expr, next.State);

            if (judged.IsFound)
            {
                return true;
            }

            below = judged.Below;
            AnyChild(next.Expr, add, skipsSubqueries);

            // The last is taken first.
            pending.Reverse(last, pending.Count - last);
        }

        return false;
    }

    private static bool AnyChild(SqlExpr expr, Func<SqlExpr, bool> visit, bool skipsSubqueries) =>
        expr switch
        {
            ComparisonExpr c => visit(c.Left) || visit(c.Right),
            RowComparisonExpr r => r.Pairs.Any(x => visit(x.Left) || visit(x.Right)),
            ComparedWholeExpr c => visit(c.Operand),
            LogicalExpr l => visit(l.Left) || visit(l.Right),
            NotExpr n => visit(n.Operand),
            ConditionalExpr c => visit(c.Condition),
            AnyOfExpr x => AnyInList(x.Conditions, visit),
            InExpr x => visit(x.Operand) || AnyInList(x.Items, visit),
            InListExpr x => visit(x.Operand) || visit(x.List),
            ExistsExpr x => !skipsSubqueries && AnyInExists(x, visit),
            GroupExpr g => visit(g.Inner),
            IsNullExpr n => visit(n.Operand),
            SameKeyValueExpr s => visit(s.Column) || visit(s.Value),
            ArithmeticExpr a => visit(a.Left) || visit(a.Right),
            NegateExpr n => visit(n.Operand),
            BitExpr b => visit(b.Left) || visit(b.Right),
            ComplementExpr c => visit(c.Operand),
            CastExpr c => visit(c.Operand),
            TextCastExpr c => visit(c.Operand),
            CollectionTextExpr c => visit(c.Operand),
            MapItemExpr c => visit(c.Map) || visit(c.Key),
            JsonValueExpr c => visit(c.Document),
            KeyTextExpr c => visit(c.Value),
            CollectionQuestionExpr c => visit(c.Column)
                || (c.Sought is not null && visit(c.Sought)),
            CollectionChangeExpr c => visit(c.Column)
                || visit(c.Operand)
                || (c.Value is not null && visit(c.Value)),
            FitExpr f => visit(f.Operand),
            ByteRangeExpr b => visit(b.Operand),
            ConcatExpr c => visit(c.Left) || visit(c.Right),
            TextFunctionExpr t => visit(t.Text) || (t.Argument is not null && visit(t.Argument)),
            MomentPartExpr m => visit(m.Moment),
            InZoneExpr z => visit(z.Instant) || visit(z.Zone),
            InstantOfPlaceExpr i => visit(i.Day) || visit(i.Time) || visit(i.Zone),
            UtcMidnightExpr m => visit(m.Day),
            LikeExpr l => visit(l.Text),
            CaseExpr c => visit(c.Condition) || visit(c.Then) || visit(c.Otherwise),
            CoalesceExpr c => visit(c.Value) || visit(c.Fallback),
            DatabaseCallExpr c => AnyInList(c.Arguments, visit),
            GuardedExpr g => AnyInList(g.Guards, visit) || visit(g.Value),
            ScalarExpr x => !skipsSubqueries && AnyInBlock(x.Block, visit),
            ExistsBlockExpr x => !skipsSubqueries && AnyInBlock(x.Block, visit),
            AggregateExpr a => (a.Value is not null && visit(a.Value))
                || (a.Filter is not null && visit(a.Filter))
                || AnyInDistinctParts(a.DistinctParts, visit),
            NotTrueExpr n => visit(n.Condition),
            PackedRowsExpr p => p.Columns.Any(visit),
            ReadsRowExpr r => visit(r.Column),
            RowNumberExpr r => AnyInOrder(r.OrderBy, visit) || AnyInKeys(r.PartitionBy, visit),
            WithinFirstExpr w => visit(w.Place),
            ColumnExpr
            or HeldValueExpr
            or RowValueExpr
            or ParamExpr
            or CheckConditionExpr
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
            or OneExpr => false,
            _ => throw new NotSupportedException($"Unknown expression: {expr.GetType().Name}"),
        };

    private static bool AnyInBlock(SelectBlock block, Func<SqlExpr, bool> visit)
    {
        if (block.Held.Any(x => AnyInBlock(x.Block, visit)))
        {
            return true;
        }

        if (block.From is BlockSource source && AnyInBlock(source.Block, visit))
        {
            return true;
        }

        if (block.From is PackedSource packed && visit(packed.Value))
        {
            return true;
        }

        if (block.From is CombinedSource combined && combined.Blocks.Any(x => AnyInBlock(x, visit)))
        {
            return true;
        }

        foreach (var item in block.Items)
        {
            if (AnyInItem(item, visit))
            {
                return true;
            }
        }

        foreach (var join in block.Joins)
        {
            if (AnyInJoin(join, visit))
            {
                return true;
            }
        }

        if (AnyInList(block.Where, visit) || AnyInList(block.Having, visit))
        {
            return true;
        }

        return AnyInKeys(block.GroupBy, visit) || AnyInOrder(block.OrderBy, visit);
    }

    private static bool AnyInKeys(EquatableArray<SqlGroupExpr> keys, Func<SqlExpr, bool> visit)
    {
        foreach (var key in keys)
        {
            if (visit(key.Expr))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AnyInItem(SqlSelectItem item, Func<SqlExpr, bool> visit) =>
        item switch
        {
            ExpressionItem x => visit(x.Expr),
            CollectionItem x => AnyInBlock(x.Rows, visit),
            _ => throw new NotSupportedException($"Unknown select item: {item.GetType().Name}"),
        };

    private static bool AnyInJoin(SqlJoinClause join, Func<SqlExpr, bool> visit) =>
        join switch
        {
            SqlJoin x => visit(x.On),
            ComputeJoin x => visit(x.Value) || AnyInList(x.After, visit),
            _ => throw new NotSupportedException($"Unknown join: {join.GetType().Name}"),
        };

    private static bool AnyInExists(ExistsExpr exists, Func<SqlExpr, bool> visit)
    {
        foreach (var join in exists.Joins)
        {
            if (AnyInJoin(join, visit))
            {
                return true;
            }
        }

        return AnyInList(exists.Conditions, visit);
    }

    private static bool AnyInList(EquatableArray<SqlExpr> items, Func<SqlExpr, bool> visit)
    {
        foreach (var item in items)
        {
            if (visit(item))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AnyInDistinctParts(
        EquatableArray<SqlDistinctPart> parts,
        Func<SqlExpr, bool> visit
    )
    {
        foreach (var part in parts)
        {
            if (visit(part.Expr))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AnyInOrder(EquatableArray<SqlOrderExpr> terms, Func<SqlExpr, bool> visit)
    {
        foreach (var term in terms)
        {
            if (visit(term.Expr))
            {
                return true;
            }
        }

        return false;
    }
}
