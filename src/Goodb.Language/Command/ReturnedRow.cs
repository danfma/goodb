using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Command;

/// <summary>What a write gives back of its row, where that is more than the value of each column.</summary>
/// <param name="Columns">The columns that the statement returns, each once.</param>
/// <param name="Plan">What a row of them becomes.</param>
internal sealed record ReturnedRow(IReadOnlyList<ColumnExpr> Columns, ShapePlan Plan)
{
    /// <summary>
    /// The plan of a <c>select</c> over columns alone. Its select list asks for a column as often as it is read, and has the
    /// shared part of an optional reference under a condition; here C# asks the columns that say whether it is there.
    /// </summary>
    public static ReturnedRow Of(ShapePlan plan)
    {
        var columns = new List<ColumnExpr>();
        var items = plan.Items.Cast<ExpressionItem>().Select(x => x.Expr).ToList();

        int PlaceOf(ColumnExpr column)
        {
            var place = columns.FindIndex(x => x.Column == column.Column);

            if (place >= 0)
            {
                return place;
            }

            columns.Add(column);

            return columns.Count - 1;
        }

        ResultValue Place(ResultValue value) =>
            value switch
            {
                RowRead x => WhereItIsThere(
                    items[x.Ordinal],
                    x with
                    {
                        Ordinal = PlaceOf(ColumnOf(items[x.Ordinal])!),
                    }
                ),
                RowIsNull x => new RowIsNull(PlaceOf(ColumnOf(items[x.Ordinal])!)),
                PresentValue x => x with { IsAbsent = Place(x.IsAbsent), Value = Place(x.Value) },
                Construction x => x with
                {
                    Arguments = [.. x.Arguments.Select(y => y with { Value = Place(y.Value) })],
                },
                _ => throw new System.NotSupportedException($"Not a value of the row: {value}"),
            };

        // What owns a part that is read only with its owner was asked already.
        ResultValue WhereItIsThere(SqlExpr item, RowRead read) =>
            item is GuardedExpr guarded && read.CanBeNull
                ? Enumerable
                    .Reverse(guarded.Guards)
                    .Aggregate(
                        (ResultValue)read,
                        (inner, guard) =>
                            new PresentValue(new RowIsNull(PlaceOf((ColumnExpr)guard)), inner)
                    )
                : read;

        var result = Place(plan.Result);

        return new ReturnedRow(columns, plan with { Result = result });
    }

    /// <summary>The column of the row that a value is, whether or not it is read only with its owner; null for a computed one.</summary>
    public static ColumnExpr? ColumnOf(SqlExpr value) =>
        value switch
        {
            ColumnExpr x => x,
            GuardedExpr { Value: ColumnExpr x } => x,
            _ => null,
        };
}
