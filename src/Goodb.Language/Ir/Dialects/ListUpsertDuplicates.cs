using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.ListInserts;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// Rules for how a list upsert (<c>insert … from … in … matched by … else update</c>) detects and reports a key
/// repeated in the input list across dialects.
/// </summary>
internal static class ListUpsertDuplicates
{
    /// <summary>
    /// Whether PostgreSQL checks for duplicate keys in SQL using <see cref="DuplicateKeyMarker"/> (for conditional
    /// <c>else update … if …</c> or when the statement calls a database function / scalar subquery that could itself
    /// raise <c>21000</c>).
    /// </summary>
    public static bool NeedsMarkerOnPostgreSql(InsertStatement insert) =>
        insert.Rows is not null
        && insert.OnConflict is { Update: { } update } conflict
        && HasAllKeyColumns(insert, conflict)
        && (update.Condition is not null || MayRaiseCardinalityElsewhere(insert));

    /// <summary>
    /// Whether PostgreSQL relies on the server's own <c>21000</c> cardinality violation (no window-function marker),
    /// and knows that <c>21000</c> on this statement can mean nothing other than a duplicate key in the list.
    /// </summary>
    public static bool MapsCardinalityOnPostgreSql(InsertStatement insert) =>
        insert.Rows is not null
        && insert.OnConflict is { Update: not null, ListTarget: not null } conflict
        && HasAllKeyColumns(insert, conflict)
        && !NeedsMarkerOnPostgreSql(insert);

    /// <summary>Whether SQLite checks for duplicate keys in SQL using <see cref="DuplicateKeyMarker"/>.</summary>
    public static bool NeedsMarkerOnSqlite(InsertStatement insert) =>
        insert.Rows is not null
        && insert.OnConflict is { Update: not null } conflict
        && HasAllKeyColumns(insert, conflict);

    /// <summary>The marker prefix up to the separator before the zero-based item position.</summary>
    public static string PrefixOf(InsertStatement insert, ConflictResolution conflict) =>
        conflict.ListTarget is { } target
            ? DuplicateKeyMarker.Prefix(target.Entity, target.Members, target.Parameter)
            : DuplicateKeyMarker.Prefix(
                insert.Table.Schema + "." + insert.Table.Name,
                conflict.Key,
                string.Empty
            );

    /// <summary>An ordinal column alias that does not collide with any column of the table.</summary>
    public static string UniqueOrdinalAlias(IReadOnlyList<ColumnExpr> columns)
    {
        var candidate = "__n";
        var suffix = 0;

        while (
            columns.Any(x => string.Equals(x.Column, candidate, StringComparison.OrdinalIgnoreCase))
        )
        {
            candidate = "__n" + suffix.ToString(CultureInfo.InvariantCulture);
            suffix++;
        }

        return candidate;
    }

    /// <summary>
    /// What tells that an item may meet a row at all, beside the condition of the index: that each part of its key has a
    /// value, unless two nulls are one to the index (101).
    /// </summary>
    public static IEnumerable<string> PresenceOf(
        ConflictResolution conflict,
        IEnumerable<(string Column, string Sql)> parts
    ) => parts.Where(x => !conflict.HasSameNulls(x.Column)).Select(x => x.Sql + " IS NOT NULL");

    private static bool HasAllKeyColumns(InsertStatement insert, ConflictResolution conflict)
    {
        if (conflict.Key.Count == 0)
        {
            return false;
        }

        for (var i = 0; i < conflict.Key.Count; i++)
        {
            if (!ContainsColumn(insert.Columns, conflict.Key[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsColumn(IReadOnlyList<string> columns, string name)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (columns[i] == name)
            {
                return true;
            }
        }

        return false;
    }

    private static bool MayRaiseCardinalityElsewhere(InsertStatement insert)
    {
        if (insert.Values.Any(HasCallOrScalar))
        {
            return true;
        }

        return insert.OnConflict?.Update is { } update
            && update.Assignments.Any(x => HasCallOrScalar(x.Value));
    }

    private static bool HasCallOrScalar(SqlValue value) =>
        value switch
        {
            ComputedValue c => HasCallOrScalar(c.Expr),
            NextPositionValue n => HasCallOrScalar(n.OfOwner)
                || (n.PartitionedBy is { } parts && parts.Any(HasCallOrScalar)),
            SharedPartValue s => HasCallOrScalar(s.Value)
                || s.Tests.Any(t => HasCallOrScalar(t.Claimed) || HasCallOrScalar(t.Held)),
            ParamValue or FilledValue => false,
            _ => throw new NotSupportedException($"Unknown SQL value: {value.GetType().Name}"),
        };

    private static bool HasCallOrScalar(SqlExpr expr) =>
        expr switch
        {
            DatabaseCallExpr or ScalarExpr => true,
            ComparisonExpr c => HasCallOrScalar(c.Left) || HasCallOrScalar(c.Right),
            RowComparisonExpr r => r.Pairs.Any(x =>
                HasCallOrScalar(x.Left) || HasCallOrScalar(x.Right)
            ),
            ComparedWholeExpr c => HasCallOrScalar(c.Operand),
            LogicalExpr l => HasCallOrScalar(l.Left) || HasCallOrScalar(l.Right),
            NotExpr n => HasCallOrScalar(n.Operand),
            ConditionalExpr c => HasCallOrScalar(c.Condition),
            AnyOfExpr x => x.Conditions.Any(HasCallOrScalar),
            InExpr x => HasCallOrScalar(x.Operand) || x.Items.Any(HasCallOrScalar),
            InListExpr x => HasCallOrScalar(x.Operand),
            GroupExpr g => HasCallOrScalar(g.Inner),
            IsNullExpr n => HasCallOrScalar(n.Operand),
            SameKeyValueExpr s => HasCallOrScalar(s.Value),
            ArithmeticExpr a => HasCallOrScalar(a.Left) || HasCallOrScalar(a.Right),
            NegateExpr n => HasCallOrScalar(n.Operand),
            BitExpr b => HasCallOrScalar(b.Left) || HasCallOrScalar(b.Right),
            ComplementExpr c => HasCallOrScalar(c.Operand),
            CastExpr c => HasCallOrScalar(c.Operand),
            TextCastExpr c => HasCallOrScalar(c.Operand),
            CollectionTextExpr c => HasCallOrScalar(c.Operand),
            MapItemExpr c => HasCallOrScalar(c.Map) || HasCallOrScalar(c.Key),
            JsonValueExpr j => HasCallOrScalar(j.Document),
            KeyTextExpr c => HasCallOrScalar(c.Value),
            CollectionQuestionExpr c => HasCallOrScalar(c.Column)
                || (c.Sought is not null && HasCallOrScalar(c.Sought)),
            CollectionChangeExpr c => HasCallOrScalar(c.Column)
                || HasCallOrScalar(c.Operand)
                || (c.Value is not null && HasCallOrScalar(c.Value)),
            FitExpr f => HasCallOrScalar(f.Operand),
            ByteRangeExpr b => HasCallOrScalar(b.Operand),
            ConcatExpr c => HasCallOrScalar(c.Left) || HasCallOrScalar(c.Right),
            TextFunctionExpr t => HasCallOrScalar(t.Text)
                || (t.Argument is not null && HasCallOrScalar(t.Argument)),
            MomentPartExpr m => HasCallOrScalar(m.Moment),
            InZoneExpr z => HasCallOrScalar(z.Instant) || HasCallOrScalar(z.Zone),
            InstantOfPlaceExpr i => HasCallOrScalar(i.Day)
                || HasCallOrScalar(i.Time)
                || HasCallOrScalar(i.Zone),
            UtcMidnightExpr m => HasCallOrScalar(m.Day),
            LikeExpr l => HasCallOrScalar(l.Text),
            CaseExpr c => HasCallOrScalar(c.Condition)
                || HasCallOrScalar(c.Then)
                || HasCallOrScalar(c.Otherwise),
            CoalesceExpr c => HasCallOrScalar(c.Value) || HasCallOrScalar(c.Fallback),
            NextPositionExpr n => HasCallOrScalar(n.Next),
            GuardedExpr g => g.Guards.Any(HasCallOrScalar) || HasCallOrScalar(g.Value),
            AggregateExpr a => (a.Value is not null && HasCallOrScalar(a.Value))
                || (a.Filter is not null && HasCallOrScalar(a.Filter))
                || a.DistinctParts.Any(x => HasCallOrScalar(x.Expr)),
            NotTrueExpr n => HasCallOrScalar(n.Condition),
            ExistsExpr e => e.Conditions.Any(HasCallOrScalar),
            ExistsBlockExpr => true,
            RowNumberExpr r => r.OrderBy.Any(x => HasCallOrScalar(x.Expr))
                || r.PartitionBy.Any(x => HasCallOrScalar(x.Expr)),
            WithinFirstExpr w => HasCallOrScalar(w.Place),
            ColumnExpr
            or HeldValueExpr
            or PackedRowsExpr
            or ReadsRowExpr
            or RowValueExpr
            or CheckConditionExpr
            or ParamExpr
            or LiteralExpr
            or WrittenValueExpr
            or NullExpr
            or InstantExpr
            or WallClockExpr
            or NowExpr
            or SessionExpr
            or OneExpr
            or DateExpr
            or TimeExpr
            or FilledExpr => false,
            _ => throw new NotSupportedException($"Unknown expression: {expr.GetType().Name}"),
        };
}
