using System.Collections.Generic;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// The parameters that can leave an expression without a value (052), also through the values that are computed
/// once and read as columns.
/// </summary>
internal sealed class MissingValues
{
    private readonly Dictionary<string, string> _computed = [];

    /// <summary>Keeps what the value computed under <paramref name="alias"/> is made of.</summary>
    /// <param name="alias">The alias of the computed value.</param>
    /// <param name="value">The expression that computes it.</param>
    /// <param name="parameterOf">The parameter a bound value is, when it may be missing.</param>
    public void Computed(string alias, SqlExpr value, System.Func<ParamExpr, string?> parameterOf)
    {
        if (In(value, parameterOf) is { } parameter)
        {
            _computed[alias] = parameter;
        }
    }

    /// <summary>The parameter that can leave the expression without a value, or null.</summary>
    public string? In(SqlExpr expression, System.Func<ParamExpr, string?> parameterOf)
    {
        var search = new Search(_computed, parameterOf);
        search.Walk(expression);

        return search.Found;
    }

    private sealed class Search(
        IReadOnlyDictionary<string, string> computed,
        System.Func<ParamExpr, string?> parameterOf
    )
    {
        public string? Found { get; private set; }

        public void Walk(SqlExpr expression) =>
            new SqlRewriter(x => x) { Instead = Visit }.Rewrite(expression);

        // Null goes on into the expression; the expression itself stops there.
        private SqlExpr? Visit(SqlExpr expression)
        {
            switch (expression)
            {
                // What stands before '??' cannot leave it without a value.
                case CoalesceExpr coalesce:
                    Walk(coalesce.Fallback);
                    return expression;

                // Whether a value or a row is there is never missing itself, and neither is what a function that
                // always answers gives, a count or a sum.
                case AggregateExpr { Function: AggregateFunction.Count or AggregateFunction.Sum }:
                case IsNullExpr:
                case ExistsBlockExpr:
                case DatabaseCallExpr { Function.ResultCanBeNull: false }:
                    return expression;

                case ParamExpr parameter:
                    Found ??= parameterOf(parameter);
                    return expression;

                case ColumnExpr { Alias: { } alias } when computed.TryGetValue(alias, out var name):
                    Found ??= name;
                    return expression;

                default:
                    return null;
            }
        }
    }
}
