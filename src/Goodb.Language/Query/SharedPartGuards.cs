using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Reads the shared part of an optional reference as its bare column where the other conditions already leave out every
/// row without the reference, so that an index over the column is used.
/// </summary>
internal static class SharedPartGuards
{
    /// <summary>The conditions, all of which apply, without the guards that they make needless.</summary>
    /// <param name="conditions">The conditions of one block.</param>
    /// <param name="late">
    /// The aliases of the values that the block computes for each row, and of what is joined by one. SQLite applies what
    /// reads them after the values were computed, so such a condition does not spare the others a guard: the values would
    /// be computed for more rows.
    /// </param>
    public static IReadOnlyList<SqlExpr> WithoutNeedless(
        IReadOnlyList<SqlExpr> conditions,
        IReadOnlyCollection<string> late
    )
    {
        // One with a 'when' may not be there, and says nothing to the others.
        var present = conditions
            .Where(x => x is not ConditionalExpr && !SqlRewriter.Reads(x).Any(late.Contains))
            .SelectMany(ComparedColumns)
            .ToList();

        return [.. conditions.Select(x => Bare(x, [.. present, .. ComparedColumns(x)]))];
    }

    private static SqlExpr Bare(SqlExpr condition, HashSet<RowColumn> present) =>
        condition switch
        {
            ConditionalExpr x => x with { Condition = Bare(x.Condition, present) },
            GroupExpr x => x with { Inner = Bare(x.Inner, present) },
            LogicalExpr { Operator: LogicalOperator.And } x => x with
            {
                Left = Bare(x.Left, present),
                Right = Bare(x.Right, present),
            },
            ComparisonExpr { Operator: ComparisonOperator.Equal } x => x with
            {
                Left = BareSide(x.Left, present),
                Right = BareSide(x.Right, present),
            },
            _ => condition,
        };

    private static SqlExpr BareSide(SqlExpr side, HashSet<RowColumn> present) =>
        side is GuardedExpr guarded
        && guarded.Guards.All(x => x is ColumnExpr column && present.Contains(RowColumn.Of(column)))
            ? guarded.Value
            : side;

    // The columns that have a value in every row that meets the condition. Nothing but '&&' is walked into: under '||' or
    // '!' a row need not meet the comparison. A comparison with NULL is not met, so a guarded column has a value as well.
    private static IEnumerable<RowColumn> ComparedColumns(SqlExpr condition) =>
        condition switch
        {
            ConditionalExpr x => ComparedColumns(x.Condition),
            GroupExpr x => ComparedColumns(x.Inner),
            LogicalExpr { Operator: LogicalOperator.And } x => ComparedColumns(x.Left)
                .Concat(ComparedColumns(x.Right)),
            ComparisonExpr { Operator: ComparisonOperator.Equal } x => new[] { x.Left, x.Right }
                .Select(side => side is GuardedExpr guarded ? guarded.Value : side)
                .OfType<ColumnExpr>()
                .Select(RowColumn.Of),
            _ => [],
        };

    // Neither what a column is stored as nor its place in a key tells two of them apart.
    private readonly record struct RowColumn(string? Alias, string Name)
    {
        public static RowColumn Of(ColumnExpr column) => new(column.Alias, column.Column);
    }
}
