using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Hovers;

/// <summary>What a built-in aggregate function does, as a hover says it (087).</summary>
internal static class AggregateTelling
{
    public static (string Declaration, string Comment)? Of(string functionName) =>
        AggregateFunctions.ShapeOf(functionName) is { } shape
            ? (shape.Detail, shape.Summary)
            : null;
}
