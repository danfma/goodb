using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Command;

/// <summary>What a write gives back of its row, where that is more than the value of each column.</summary>
/// <param name="Columns">
/// What the statement returns: each column once, and the computed values, whose columns have no alias either.
/// </param>
/// <param name="Plan">What a row of them becomes.</param>
/// <param name="Binds">The values that the computed ones bind, after those of the rest of the statement.</param>
internal sealed record ReturnedRow(
    IReadOnlyList<SqlExpr> Columns,
    ShapePlan Plan,
    IReadOnlyList<SqlBind> Binds
)
{
    /// <summary>The row that the plan of a <c>select</c> of the written row alone describes.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="binds">The values that it binds, numbered from one.</param>
    /// <param name="boundBefore">How many values the statement binds before them.</param>
    public static ReturnedRow Of(ShapePlan plan, IReadOnlyList<SqlBind> binds, int boundBefore)
    {
        var columns = new ReturnedColumns(plan);
        var result = columns.Place(plan.Result);

        var ofTheStatement = new SqlRewriter(
            x => x with { Alias = null },
            replaceParam: x => x with { Index = x.Index + boundBefore }
        );

        return new ReturnedRow(
            [.. columns.All.Select(ofTheStatement.Rewrite)],
            plan with
            {
                Result = result,
            },
            binds
        );
    }
}
