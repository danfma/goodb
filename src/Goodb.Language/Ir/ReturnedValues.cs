using System.Collections.Generic;

namespace Goodb.SourceGeneration.Ir;

/// <summary>What a statement gives back of the row that it wrote: columns, and what is computed of them (127).</summary>
internal static class ReturnedValues
{
    /// <summary>What a statement returns, with its columns read from the source that has the alias.</summary>
    public static SqlExpr From(string alias, SqlExpr returned) =>
        new SqlRewriter(x => x with { Alias = alias }) { ReplacesColumnsOfNoSource = true }.Rewrite(
            returned
        );

    /// <summary>The columns that what a statement returns is made of.</summary>
    public static IReadOnlyList<ColumnExpr> ColumnsOf(IEnumerable<SqlExpr> returned)
    {
        var columns = new List<ColumnExpr>();

        var reader = new SqlRewriter(x =>
        {
            columns.Add(x);

            return x;
        })
        {
            ReplacesColumnsOfNoSource = true,
        };

        foreach (var value in returned)
        {
            reader.Rewrite(value);
        }

        return columns;
    }
}
