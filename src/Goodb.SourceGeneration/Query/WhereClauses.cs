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
        EquatableArray<QueryParameter> parameters
    )
    {
        var translator = new PredicateTranslator(scope);
        var conditions = new List<SqlExpr>();

        foreach (var clause in clauses)
        {
            var errorsBefore = scope.Errors;

            var guards = CheckGuards(
                clause.When,
                clause.Condition.DescendantsAndSelf().OfType<ParameterExpression>(),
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
                RowConditions.Require(clause, scope);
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
        EquatableArray<QueryParameter> parameters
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
            .Where(x => !guards.Contains(x.Name))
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
}
