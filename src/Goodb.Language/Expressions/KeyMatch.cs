using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Compares two keys, column by column.</summary>
internal static class KeyMatch
{
    /// <summary>The condition that every column of the one equals that of the other.</summary>
    public static SqlExpr Equal(
        IEnumerable<(SqlExpr Left, SqlExpr Right, GoodbType Type)> columns
    ) => Of(columns, ComparisonOperator.Equal, LogicalOperator.And);

    /// <summary>The condition that some column of the one differs from that of the other.</summary>
    public static SqlExpr NotEqual(
        IEnumerable<(SqlExpr Left, SqlExpr Right, GoodbType Type)> columns
    ) => new GroupExpr(Of(columns, ComparisonOperator.NotEqual, LogicalOperator.Or));

    private static SqlExpr Of(
        IEnumerable<(SqlExpr Left, SqlExpr Right, GoodbType Type)> columns,
        ComparisonOperator comparison,
        LogicalOperator joined
    ) =>
        columns
            .Select(SqlExpr (x) => new ComparisonExpr(x.Left, comparison, x.Right, x.Type))
            .Aggregate((all, next) => new LogicalExpr(joined, all, next));
}
