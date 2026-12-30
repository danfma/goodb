using System;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Shared validation and result-type mapping for collection and group aggregates (087).</summary>
internal static class AggregateOperands
{
    /// <summary>Reads and checks the boolean condition passed to <c>all(…)</c>.</summary>
    public static Operand? AllCondition(UnitScope scope, Expression conditionExpr)
    {
        var operand = new PredicateTranslator(scope).Translate(conditionExpr, GoodbType.Bool);

        if (operand is null)
        {
            return null;
        }

        if (!AggregateFunctions.Accepts(AggregateKind.All, operand.Type))
        {
            scope.Report(
                DiagnosticDescriptors.InvalidAggregateValueType,
                conditionExpr.Location,
                $"'all' takes a query that selects a Bool, not {operand.TypeName}"
            );

            return null;
        }

        return scope.RefusesMissing(operand, conditionExpr.Location) ? null : operand;
    }

    /// <summary>Returns the C# result type of a summary aggregate, or reports why it does not accept the value type.</summary>
    public static GoodbType? SummaryResultType(
        UnitScope scope,
        AggregateCallExpression call,
        GoodbType value
    )
    {
        if (AggregateFunctions.ResultTypeOf(call.Kind, value) is { } result)
        {
            return result;
        }

        scope.Report(
            DiagnosticDescriptors.InvalidAggregateValueType,
            call.Location,
            $"'{call.Name}' does not take values of type {value}"
        );

        return null;
    }

    /// <summary>Maps a summary aggregate kind to its SQL aggregate function.</summary>
    public static AggregateFunction SummaryFunction(AggregateKind kind) =>
        kind switch
        {
            AggregateKind.Sum => AggregateFunction.Sum,
            AggregateKind.Average => AggregateFunction.Average,
            AggregateKind.Min => AggregateFunction.Min,
            AggregateKind.Max => AggregateFunction.Max,
            _ => throw new NotSupportedException($"Unknown aggregate: {kind}"),
        };
}
