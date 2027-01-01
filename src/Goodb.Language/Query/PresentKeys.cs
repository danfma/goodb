using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Says of a key of an <c>order by</c> that it has a value where the conditions leave out every row without one, so that
/// nothing is written about the place of the missing ones and an index in the usual order serves it (#441).
/// </summary>
internal static class PresentKeys
{
    // A column is the same whatever it is said to be kept as, and parentheses change no value.
    private static readonly SqlRewriter AsCompared = new(x => new ColumnExpr(
        x.Alias,
        x.Column,
        StoredType.Plain(GoodbType.String)
    ))
    {
        DropsGroups = true,
        ReplacesColumnsOfNoSource = true,
    };

    /// <summary>The keys, those of them that the conditions show to be there marked so.</summary>
    /// <param name="keys">The keys of an order.</param>
    /// <param name="conditions">What every row that is ordered meets.</param>
    public static IReadOnlyList<SqlOrderExpr> Judged(
        IReadOnlyList<SqlOrderExpr> keys,
        IEnumerable<SqlExpr> conditions
    )
    {
        if (!keys.Any(x => x.CanBeNull && SameEachTime(x.Expr) is not null))
        {
            return keys;
        }

        var present = new HashSet<SqlExpr>(
            conditions
                .SelectMany(KeyOfRows.Conjuncts)
                .SelectMany(ComparedValues)
                .Select(SameEachTime)
                .OfType<SqlExpr>()
        );

        return
        [
            .. keys.Select(x =>
                x.CanBeNull && SameEachTime(x.Expr) is { } value && present.Contains(value)
                    ? x with
                    {
                        CanBeNull = false,
                    }
                    : x
            ),
        ];
    }

    // A condition says of a key that it is there where both are this same expression: one may be missing where its members
    // are not. Null where it may give another value each time that it is written.
    private static SqlExpr? SameEachTime(SqlExpr value) =>
        SqlInspect.MayChange(value) ? null : AsCompared.Rewrite(value);

    // A missing value meets no comparison, '!=' as little as the others, since it is '<>', and is 'in' no list. It does meet
    // 'not in' where the list is empty. Anything else, one under a 'when' too, says nothing.
    private static IEnumerable<SqlExpr> ComparedValues(SqlExpr condition) =>
        condition switch
        {
            IsNullExpr { Negated: true } x => WithValue(x.Operand),
            ComparisonExpr
            {
                Operator: ComparisonOperator.Equal
                    or ComparisonOperator.NotEqual
                    or ComparisonOperator.Less
                    or ComparisonOperator.LessOrEqual
                    or ComparisonOperator.Greater
                    or ComparisonOperator.GreaterOrEqual
            } x => WithValue(x.Left).Concat(WithValue(x.Right)),
            InExpr { Negated: false } x => WithValue(x.Operand),
            InListExpr { Negated: false } x => WithValue(x.Operand),
            _ => [],
        };

    // A number of another type and a part of an optional reference are missing where their column is.
    private static IEnumerable<SqlExpr> WithValue(SqlExpr operand) =>
        operand switch
        {
            GroupExpr x => WithValue(x.Inner),
            CastExpr x => [x, .. WithValue(x.Operand)],
            GuardedExpr x => [x, .. WithValue(x.Value)],
            _ => [operand],
        };
}
