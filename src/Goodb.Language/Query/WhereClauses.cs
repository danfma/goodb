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

            // In a unit with 'from', the enclosing clause already checked every optional parameter in its tree
            // and nested 'where' clauses cannot declare their own 'when' (UnitParser.AllowsWhenHere).
            var guards =
                isNested && !scope.Unit.WithoutFrom
                    ? []
                    : CheckGuards(
                        clause.When,
                        ParametersToCheck(clause.Condition, scope),
                        "where " + clause.ConditionText,
                        scope,
                        parameters
                    );

            // A clause of a query inside another one's condition is part of that condition, and of its 'when'.
            var around = scope.Guards;
            scope.Guards = [.. around.Concat(guards).Distinct()];
            var condition = translator.Condition(clause.Condition);
            scope.Guards = around;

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
    /// Checks a clause's <c>when</c> and returns the parameters it names. An omitted value must remove the clause,
    /// so <c>when</c> has to name every optional parameter the clause uses (FR-013).
    /// </summary>
    public static List<string> CheckGuards(
        EquatableArray<ParameterExpression> when,
        IEnumerable<ParameterExpression> used,
        string clauseText,
        UnitScope scope,
        IReadOnlyList<QueryParameter> parameters
    )
    {
        foreach (var guard in when)
        {
            if (scope.Unit.Bindings.ContainsKey(guard.Name))
            {
                scope.Report(DiagnosticDescriptors.InvalidGuard, guard.Location, guard.Name);
            }
            else if (!parameters.Any(x => x.Name == guard.Name))
            {
                scope.ReportUnknown(guard.Name, guard.Location);
            }
            else if (!parameters.Any(x => x.Name == guard.Name && x.IsOptional))
            {
                scope.Report(DiagnosticDescriptors.InvalidGuard, guard.Location, guard.Name);
            }
        }

        var guards = when.Select(x => x.Name).Distinct().ToList();

        var unguarded = used.Where(x => parameters.Any(p => p.Name == x.Name && p.IsOptional))
            .Where(x => !guards.Contains(x.Name) && !IsGuardedAround(x.Name, scope))
            .ToList();

        // A 'when' that names nothing was reported, and may be the one that is missing.
        var isUnknown = when.Any(x => parameters.All(p => p.Name != x.Name));

        if (unguarded.Count > 0 && !isUnknown)
        {
            var missing = unguarded.Select(x => x.Name).Distinct();
            var required = string.Join(" && ", guards.Concat(missing));

            scope.Report(
                DiagnosticDescriptors.OptionalWithoutGuard,
                unguarded[0].Location,
                unguarded[0].Name,
                $"{clauseText} when {required}"
            );
        }

        return guards;
    }

    /// <summary>
    /// Reports each optional parameter of <paramref name="expression"/>, a value that has no <c>when</c>, unless a
    /// <c>when</c> around it names the parameter.
    /// </summary>
    public static void RefuseOptional(
        Expression expression,
        string clause,
        UnitScope scope,
        IEnumerable<QueryParameter> parameters
    )
    {
        foreach (var used in ParametersToCheck(expression, scope))
        {
            if (
                parameters.Any(x => x.Name == used.Name && x.IsOptional)
                && !IsGuardedAround(used.Name, scope)
                && !scope.IsInvalid(used.Location)
            )
            {
                scope.Invalid(
                    used.Location,
                    $"'{used.Name}' is optional, and '{clause}' has no 'when' to leave it out"
                );
            }
        }
    }

    // A 'when' around the parentheses holds for all in them.
    private static bool IsGuardedAround(string parameter, UnitScope scope) =>
        scope.Guards.Contains(parameter);

    // The clauses of a query in parentheses have a 'when' of their own where the unit has no 'from', and where the query
    // is the source of the unit or has a name before it (098); they are checked by themselves there. Elsewhere what holds
    // the parentheses is checked with all that they hold.
    private static IEnumerable<ParameterExpression> ParametersToCheck(
        Expression expression,
        UnitScope scope
    ) => OwnParameters(expression, scope.Unit.WithoutFrom);

    private static IEnumerable<ParameterExpression> OwnParameters(
        Expression expression,
        bool ownsEveryQuery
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

        foreach (var child in expression.Children)
        {
            foreach (var nested in OwnParameters(child, ownsEveryQuery))
            {
                yield return nested;
            }
        }
    }
}
