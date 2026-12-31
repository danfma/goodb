using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>Turns the <c>where</c> clauses of a unit into SQL conditions and checks their <c>when</c>.</summary>
internal static class WhereClauses
{
    public static IReadOnlyList<SqlExpr> Translate(
        IEnumerable<WhereClause> clauses,
        UnitScope scope,
        IReadOnlyList<QueryParameter> parameters,
        RowSymbol? row = null,
        bool isNested = false
    )
    {
        var translator = new PredicateTranslator(scope);
        var conditions = new List<SqlExpr>();

        foreach (var clause in clauses)
        {
            var errorsBefore = scope.Errors;

            // In a unit with 'from', the enclosing clause asks for every parameter in its tree, and nested 'where'
            // clauses cannot declare their own 'when' (UnitParser.AllowsWhenHere).
            var isPartOfAnother = isNested && !scope.Unit.WithoutFrom;
            var guards = isPartOfAnother ? [] : CheckGuards(clause.When, scope, parameters);

            var condition = isPartOfAnother
                ? translator.Condition(clause.Condition)
                : Read(
                    new OmissibleClause(
                        "where " + clause.ConditionText,
                        guards,
                        [.. ParametersToCheck(clause.Condition, scope)],
                        [.. ParametersToCheck(clause.Condition, scope, isValueNeeded: true)]
                    ),
                    clause.When,
                    scope,
                    parameters,
                    () => translator.Condition(clause.Condition)
                );

            // A condition that is wrong already is reported for what is wrong with it.
            if (scope.Errors == errorsBefore)
            {
                RowConditions.Require(clause, scope, row);
            }

            if (condition is not null)
            {
                conditions.Add(
                    guards.Count > 0 ? new ConditionalExpr(condition, [.. guards]) : condition
                );
            }
        }

        return conditions;
    }

    /// <summary>
    /// Checks a clause's <c>when</c> and returns the parameters it names. Each has to be one that may be missing, of a
    /// query: a write has no clause that can be left out (100).
    /// </summary>
    public static List<string> CheckGuards(
        EquatableArray<ParameterExpression> when,
        UnitScope scope,
        IReadOnlyList<QueryParameter> parameters,
        bool isOfQuery = true
    )
    {
        foreach (var guard in when)
        {
            var declared = parameters.FirstOrDefault(x => x.Name == guard.Name);

            if (declared is null && !scope.Unit.Bindings.ContainsKey(guard.Name))
            {
                scope.ReportUnknown(guard.Name, guard.Location);
            }
            else if (declared is not { MayBeMissing: true } || !isOfQuery)
            {
                scope.Report(DiagnosticDescriptors.InvalidGuard, guard.Location, guard.Name);
            }
        }

        return when.Select(x => x.Name).Distinct().ToList();
    }

    /// <summary>
    /// Reads a clause under its <c>when</c>, and then reports the parameters that are null when they are left out, whose
    /// value the clause needs, and which its <c>when</c> does not name (FR-013).
    /// </summary>
    public static T Read<T>(
        OmissibleClause clause,
        EquatableArray<ParameterExpression> when,
        UnitScope scope,
        IReadOnlyList<QueryParameter> parameters,
        System.Func<T> read
    )
    {
        var result = scope.Under(
            clause,
            () =>
            {
                AskForOmitted(clause, scope, parameters);

                return read();
            }
        );

        // A 'when' that names nothing was reported, and may be the one that is missing.
        var isUnknown = when.Any(x => parameters.All(p => p.Name != x.Name));

        if (clause.Unguarded is { } unguarded && !isUnknown)
        {
            scope.Report(
                DiagnosticDescriptors.MissingWithoutWhen,
                unguarded.Location,
                unguarded.Name,
                clause.Corrected
            );
        }

        return result;
    }

    // What a clause makes of a value that is not there may leave no trace: 'count' of nothing is a number. So one that is
    // null when it is left out is asked for wherever nothing is said of its absence.
    private static void AskForOmitted(
        OmissibleClause clause,
        UnitScope scope,
        IReadOnlyList<QueryParameter> parameters
    )
    {
        foreach (var omitted in parameters.Where(x => x.IsNullWhenLeftOut))
        {
            if (clause.IsValueNeeded(omitted.Name) && !scope.IsGuarded(omitted.Name))
            {
                clause.Needs(omitted.Name);
            }
        }
    }

    // The clauses of a query in parentheses have a 'when' of their own where the unit has no 'from', and where the query
    // is the source of the unit or has a name before it (098); they are checked by themselves there. Elsewhere what holds
    // the parentheses is checked with all that they hold.
    private static IEnumerable<ParameterExpression> ParametersToCheck(
        Expression expression,
        UnitScope scope,
        bool isValueNeeded = false
    ) => OwnParameters(expression, scope.Unit.WithoutFrom, isValueNeeded);

    private static IEnumerable<ParameterExpression> OwnParameters(
        Expression expression,
        bool ownsEveryQuery,
        bool isValueNeeded
    )
    {
        if (expression is SubqueryExpression query && (ownsEveryQuery || query.OwnsGuards))
        {
            yield break;
        }

        if (expression is ParameterExpression parameter)
        {
            yield return parameter;
        }

        // The left of '??' and what 'is null' asks for say what a missing value is.
        var children = expression switch
        {
            NullTestExpression when isValueNeeded => [],
            CoalesceExpression x when isValueNeeded => [x.Right],
            _ => expression.Children,
        };

        foreach (var child in children)
        {
            foreach (var nested in OwnParameters(child, ownsEveryQuery, isValueNeeded))
            {
                yield return nested;
            }
        }
    }
}
