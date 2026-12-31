using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir;

/// <summary>
/// Bounds a stored instant in UTC where a condition compares its day in a time zone (093), so that the index of the
/// instant is used. The condition stays: no zone is a day away from UTC, so the bounds hold every row that it keeps and
/// some more, whatever the zone is.
/// </summary>
internal sealed class InstantRanges
{
    private readonly bool _isBare;
    private readonly HashSet<string> _tables;
    private readonly HashSet<string> _own;
    private readonly HashSet<string> _rowAliases;
    private readonly Dictionary<string, SqlExpr> _computed;
    private readonly IReadOnlyList<SqlExpr> _where;

    private InstantRanges(
        IReadOnlyList<SqlExpr> where,
        RowSource? from,
        IEnumerable<string> sources,
        IReadOnlyList<SqlJoinClause> joins,
        IEnumerable<string> around
    )
    {
        var joined = joins.OfType<SqlJoin>().ToList();

        var related = where
            .OfType<ExistsExpr>()
            .SelectMany(x => x.Joins)
            .OfType<SqlJoin>()
            .ToList();

        _isBare = from is TableSource { Alias: null };
        _tables = [.. Tables(from, joins)];
        _rowAliases = [.. RowAliases(around, from, joins), .. Tables(from: null, related)];

        // A row that is joined, here or in the 'EXISTS' of a write, is of the row that it is joined to.
        _own =
        [
            .. sources,
            .. _tables,
            .. joined.SelectMany(x => SqlRewriter.Reads(x.On)),
            .. related.Select(x => x.Target.Alias).OfType<string>(),
        ];

        _computed = joins.OfType<ComputeJoin>().ToDictionary(x => x.Alias, x => x.Value);
        _where = where;
    }

    /// <summary>The conditions, with the bounds of the instants that they compare the day of.</summary>
    // A block that is lowered to a step comes here again, so what is there already is not added.
    private IEnumerable<SqlExpr> Bounded => _where.SelectMany(WithBounds);

    private IEnumerable<SqlExpr> WithBounds(SqlExpr condition)
    {
        var bounds = Conjuncts(condition)
            .OfType<ComparisonExpr>()
            .SelectMany(BoundsOf)
            .Where(x => !_where.SelectMany(Conjuncts).Contains(x))
            .Distinct()
            .ToList();

        if (bounds.Count == 0)
        {
            return [condition];
        }

        // Apart from what is computed, which may be of a later step, since the bounds are of the table.
        return SqlRewriter.Reads(condition).Any(_computed.ContainsKey)
            ? [condition, UnderSameGuards(condition, Conjunction(bounds))]
            : [UnderSameGuards(condition, Conjunction([Unguarded(condition), .. bounds]))];
    }

    private IEnumerable<SqlExpr> BoundsOf(ComparisonExpr comparison)
    {
        var (left, right) = (comparison.Left, comparison.Right);

        return BoundsOf(left, comparison.Operator, right)
            ?? BoundsOf(right, Exchanged(comparison.Operator), left)
            ?? [];
    }

    private IEnumerable<SqlExpr>? BoundsOf(
        SqlExpr side,
        ComparisonOperator comparison,
        SqlExpr other
    )
    {
        // The other members of the time, and an instant that no table stores, have no range that an index serves.
        if (
            Written(side) is not MomentPartExpr { Part: MomentPart.Date } part
            || Written(part.Moment) is not InZoneExpr zoned
            || Written(zoned.Instant) is not ColumnExpr instant
            || !IsStored(instant)
        )
        {
            return null;
        }

        // The day is written again, so it is one that costs nothing and has no effect.
        var day = InPlace(other);

        if (SqlInspect.Any(day, IsOfTheRowOrCostly))
        {
            return null;
        }

        var bounds = Bounds(instant, comparison, day).ToList();

        return bounds.Count > 0 && ZoneIsKnown(zoned) is { } known ? bounds.Concat(known) : null;
    }

    // The database refuses a zone that it does not know when it reads the time of a row, and with the bounds it may
    // read none. One that is the same for every row is asked for once, so that the statement is still refused. The
    // column of a row is refused with its row. Any other has no bounds, which is what null says.
    private IEnumerable<SqlExpr>? ZoneIsKnown(InZoneExpr zoned)
    {
        var zone = InPlace(zoned.Zone);

        if (SqlInspect.Any(zone, x => x is ColumnExpr || IsCostly(x)))
        {
            return IsColumnOfARow(zone) ? [] : null;
        }

        return [new IsNullExpr(zoned with { Instant = new NowExpr(), Zone = zone }, Negated: true)];
    }

    // A value that the query around computes is read as a column too, of an alias that is of no table.
    private bool IsColumnOfARow(SqlExpr zone) =>
        zone switch
        {
            GroupExpr group => IsColumnOfARow(group.Inner),
            GuardedExpr guarded => IsColumnOfARow(guarded.Value),
            ColumnExpr column => column.Alias is null
                ? _isBare
                : _rowAliases.Contains(column.Alias),
            _ => false,
        };

    private bool IsStored(ColumnExpr column) =>
        column.Alias is null ? _isBare : _tables.Contains(column.Alias);

    private bool IsOfTheRowOrCostly(SqlExpr expression) =>
        expression switch
        {
            ColumnExpr column => column.Alias is null || _own.Contains(column.Alias),
            _ => IsCostly(expression),
        };

    private static bool IsCostly(SqlExpr expression) =>
        expression is DatabaseCallExpr or AggregateExpr or RowValueExpr
        || SqlInspect.IsSubqueryNode(expression);

    // The expression with what each column that is computed for a row stands for.
    private SqlExpr InPlace(SqlExpr expression) =>
        new SqlRewriter(x =>
            x.Alias is { } alias && _computed.TryGetValue(alias, out var value) ? InPlace(value) : x
        ).Rewrite(expression);

    private SqlExpr Written(SqlExpr expression) =>
        expression switch
        {
            GroupExpr group => Written(group.Inner),
            ColumnExpr { Alias: { } alias } when _computed.TryGetValue(alias, out var value) =>
                Written(value),
            _ => expression,
        };

    /// <summary>The aliases whose columns are those of a stored row, inside a source and its joins.</summary>
    /// <param name="around">Those of what the source is inside of.</param>
    /// <param name="from">The source.</param>
    /// <param name="joins">Its joins.</param>
    // A source that is no table hides the table around of the same name, as an inner query may repeat one that the
    // query around joins later. No other alias repeats one that is visible, which the planner sees to.
    public static HashSet<string> RowAliases(
        IEnumerable<string> around,
        RowSource? from,
        IReadOnlyList<SqlJoinClause> joins
    )
    {
        var aliases = new HashSet<string>(around);

        if (from is not (null or TableSource) && from.Alias is { } hidden)
        {
            aliases.Remove(hidden);
        }

        aliases.UnionWith(Tables(from, joins));

        return aliases;
    }

    private static IEnumerable<string> Tables(
        RowSource? from,
        IReadOnlyList<SqlJoinClause> joins
    ) =>
        joins
            .OfType<SqlJoin>()
            .Select(x => x.Target)
            .Concat(new[] { from }.OfType<TableSource>())
            .Select(x => x.Alias)
            .OfType<string>();

    /// <summary>The block with the bounds of the instants that its <c>WHERE</c> compares the day of.</summary>
    /// <param name="block">The block.</param>
    /// <param name="around">The aliases of the tables of what the block is inside of.</param>
    public static SelectBlock Added(SelectBlock block, IEnumerable<string> around) =>
        block.Where.Count == 0
            ? block
            : block with
            {
                Where =
                [
                    .. new InstantRanges(
                        block.Where,
                        block.From,
                        BlockSealer.Defines(block),
                        block.Joins,
                        around
                    ).Bounded,
                ],
            };

    /// <summary>The conditions of a statement that writes the rows of one table, with their bounds.</summary>
    public static IReadOnlyList<SqlExpr> Added(
        IReadOnlyList<SqlExpr> where,
        TableRef table,
        string? alias,
        IEnumerable<string> around
    ) => [.. new InstantRanges(where, new TableSource(table, alias), [], [], around).Bounded];

    /// <summary>The conditions over sources that are joined to the row of the statement around, with their bounds.</summary>
    public static IReadOnlyList<SqlExpr> Added(ExistsExpr exists, IEnumerable<string> around) =>
        [.. new InstantRanges(exists.Conditions, from: null, [], exists.Joins, around).Bounded];

    // A zone is up to sixteen hours from UTC, on either side. The upper bound is taken in, since the last day of the
    // calendar may have no end after it: PostgreSQL holds that day, and the last instant, as infinity.
    private static IEnumerable<SqlExpr> Bounds(
        ColumnExpr instant,
        ComparisonOperator comparison,
        SqlExpr day
    )
    {
        ComparisonExpr From(int days) => Bound(ComparisonOperator.GreaterOrEqual, days);
        ComparisonExpr Until(int days) => Bound(ComparisonOperator.LessOrEqual, days);

        ComparisonExpr Bound(ComparisonOperator side, int days) =>
            new(instant, side, new UtcMidnightExpr(day, days), GoodbType.DateTime);

        return comparison switch
        {
            ComparisonOperator.Equal => [From(-1), Until(2)],
            ComparisonOperator.Less => [Until(1)],
            ComparisonOperator.LessOrEqual => [Until(2)],
            ComparisonOperator.Greater => [From(0)],
            ComparisonOperator.GreaterOrEqual => [From(-1)],
            _ => [],
        };
    }

    // What has to hold for the condition to hold. Under '||' and '!' nothing has.
    private static IEnumerable<SqlExpr> Conjuncts(SqlExpr condition) =>
        condition switch
        {
            ConditionalExpr x => Conjuncts(x.Condition),
            GroupExpr x => Conjuncts(x.Inner),
            LogicalExpr { Operator: LogicalOperator.And } x => Conjuncts(x.Left)
                .Concat(Conjuncts(x.Right)),
            ExistsExpr x => x.Conditions.SelectMany(Conjuncts),
            _ => [condition],
        };

    private static SqlExpr Unguarded(SqlExpr condition) =>
        condition is ConditionalExpr conditional ? conditional.Condition : condition;

    // The bounds leave the statement with the condition that they are of.
    private static SqlExpr UnderSameGuards(SqlExpr condition, SqlExpr bounds) =>
        condition is ConditionalExpr conditional ? conditional with { Condition = bounds } : bounds;

    private static SqlExpr Conjunction(IEnumerable<SqlExpr> conditions) =>
        conditions.Aggregate((x, y) => new LogicalExpr(LogicalOperator.And, x, y));

    private static ComparisonOperator Exchanged(ComparisonOperator comparison) =>
        comparison switch
        {
            ComparisonOperator.Less => ComparisonOperator.Greater,
            ComparisonOperator.LessOrEqual => ComparisonOperator.GreaterOrEqual,
            ComparisonOperator.Greater => ComparisonOperator.Less,
            ComparisonOperator.GreaterOrEqual => ComparisonOperator.LessOrEqual,
            _ => comparison,
        };
}
