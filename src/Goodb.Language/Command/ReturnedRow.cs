using System.Collections.Generic;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Command;

/// <summary>What a write gives back of its row, where that is more than the value of each column.</summary>
/// <param name="Columns">The columns that the statement returns, each once.</param>
/// <param name="Plan">What a row of them becomes.</param>
internal sealed record ReturnedRow(IReadOnlyList<ColumnExpr> Columns, ShapePlan Plan)
{
    /// <summary>The row that the plan of a <c>select</c> of its columns alone describes.</summary>
    public static ReturnedRow Of(ShapePlan plan)
    {
        var columns = new ReturnedColumns(plan);
        var result = columns.Place(plan.Result);

        return new ReturnedRow(columns.All, plan with { Result = result });
    }
}
