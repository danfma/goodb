using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Says of a key of an <c>order by</c> that it has a value where the conditions leave out every row without one, so that
/// nothing is written about the place of the missing ones and an index in the usual order serves it (#441).
/// </summary>
internal static class PresentKeys
{
    /// <summary>The keys, those of them that the conditions show to be there marked so.</summary>
    /// <param name="keys">The keys of an order.</param>
    /// <param name="conditions">What every row that is ordered meets.</param>
    public static IReadOnlyList<SqlOrderExpr> Judged(
        IReadOnlyList<SqlOrderExpr> keys,
        IEnumerable<SqlExpr> conditions
    )
    {
        if (!keys.Any(x => x.CanBeNull && KeyColumn(x.Expr) is not null))
        {
            return keys;
        }

        var present = new HashSet<RowColumn>(
            conditions.SelectMany(KeyOfRows.Conjuncts).SelectMany(ColumnsWithValue)
        );

        return
        [
            .. keys.Select(x =>
                x.CanBeNull && KeyColumn(x.Expr) is { } column && present.Contains(column)
                    ? x with
                    {
                        CanBeNull = false,
                    }
                    : x
            ),
        ];
    }

    // Only a plain member, which is what an index has. An expression may be missing where its members are not.
    private static RowColumn? KeyColumn(SqlExpr key) =>
        key switch
        {
            GroupExpr x => KeyColumn(x.Inner),
            ColumnExpr x => RowColumn.Of(x),
            _ => null,
        };

    // A missing value meets no comparison, '!=' as little as the others, since it is '<>', and is 'in' no list. It does meet
    // 'not in' where the list is empty. Anything else, one under a 'when' too, says nothing.
    private static IEnumerable<RowColumn> ColumnsWithValue(SqlExpr condition) =>
        condition switch
        {
            IsNullExpr { Negated: true } x => ComparedColumn(x.Operand),
            ComparisonExpr
            {
                Operator: ComparisonOperator.Equal
                    or ComparisonOperator.NotEqual
                    or ComparisonOperator.Less
                    or ComparisonOperator.LessOrEqual
                    or ComparisonOperator.Greater
                    or ComparisonOperator.GreaterOrEqual
            } x => ComparedColumn(x.Left).Concat(ComparedColumn(x.Right)),
            InExpr { Negated: false } x => ComparedColumn(x.Operand),
            InListExpr { Negated: false } x => ComparedColumn(x.Operand),
            _ => [],
        };

    // A number of another type and a part of an optional reference are missing where their column is.
    private static IEnumerable<RowColumn> ComparedColumn(SqlExpr operand) =>
        operand switch
        {
            GroupExpr x => ComparedColumn(x.Inner),
            CastExpr x => ComparedColumn(x.Operand),
            GuardedExpr x => ComparedColumn(x.Value),
            ColumnExpr x => [RowColumn.Of(x)],
            _ => [],
        };
}
