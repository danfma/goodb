using System.Collections.Generic;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Compares two keys, column by column.</summary>
internal static class KeyMatch
{
    /// <summary>The condition that every column of the one equals that of the other.</summary>
    public static SqlExpr Equal(IEnumerable<(SqlExpr Left, SqlExpr Right, GoodbType Type)> columns) =>
        Of(columns, ComparisonOperator.Equal, LogicalOperator.And)!;

    /// <summary>The condition that some column of the one differs from that of the other.</summary>
    public static SqlExpr NotEqual(
        IEnumerable<(SqlExpr Left, SqlExpr Right, GoodbType Type)> columns
    ) => new GroupExpr(Of(columns, ComparisonOperator.NotEqual, LogicalOperator.Or)!);

    private static SqlExpr? Of(
        IEnumerable<(SqlExpr Left, SqlExpr Right, GoodbType Type)> columns,
        ComparisonOperator comparison,
        LogicalOperator joined
    )
    {
        SqlExpr? condition = null;

        foreach (var (left, right, type) in columns)
        {
            var compared = new ComparisonExpr(left, comparison, right, type);

            condition = condition is null ? compared : new LogicalExpr(joined, condition, compared);
        }

        return condition;
    }
}
