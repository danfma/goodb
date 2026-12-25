using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>The SQL spelling of a comparison, common to the dialects.</summary>
internal static class SqlOperator
{
    public static string Of(ComparisonOperator comparison) =>
        comparison switch
        {
            ComparisonOperator.Equal => "=",
            ComparisonOperator.NotEqual => "<>",
            ComparisonOperator.Less => "<",
            ComparisonOperator.LessOrEqual => "<=",
            ComparisonOperator.Greater => ">",
            ComparisonOperator.GreaterOrEqual => ">=",
            _ => throw new System.NotSupportedException($"Unknown comparison: {comparison}"),
        };
}
