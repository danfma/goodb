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
            var guards = Guards(clause, scope, parameters);
            CheckOptionalUses(clause, guards, scope, parameters);

            scope.Guards = guards;
            var condition = translator.Condition(clause.Condition);
            scope.Guards = [];

            if (condition is not null)
            {
                conditions.Add(
                    guards.Count > 0 ? new ConditionalExpr(condition, guards) : condition
                );
            }
        }

        return conditions;
    }

    private static List<string> Guards(
        WhereClause clause,
        UnitScope scope,
        EquatableArray<QueryParameter> parameters
    )
    {
        foreach (var guard in clause.When)
        {
            if (!parameters.Any(x => x.Name == guard.Name && x.IsOptional))
            {
                scope.Report(DiagnosticDescriptors.InvalidGuard, guard.Location, guard.Name);
            }
        }

        return [.. clause.When.Select(x => x.Name).Distinct()];
    }

    // An omitted value must remove the clause, so 'when' has to name every optional parameter in it (FR-013).
    private static void CheckOptionalUses(
        WhereClause clause,
        List<string> guards,
        UnitScope scope,
        EquatableArray<QueryParameter> parameters
    )
    {
        var unguarded = clause
            .Condition.DescendantsAndSelf()
            .OfType<ParameterExpression>()
            .Where(x => parameters.Any(p => p.Name == x.Name && p.IsOptional))
            .Where(x => !guards.Contains(x.Name))
            .ToList();

        if (unguarded.Count == 0)
        {
            return;
        }

        var missing = unguarded.Select(x => x.Name).Distinct();
        var when = string.Join(" && ", guards.Concat(missing).Select(x => "@" + x));

        scope.Report(
            DiagnosticDescriptors.OptionalWithoutGuard,
            unguarded[0].Location,
            unguarded[0].Name,
            $"where {clause.ConditionText} when {when}"
        );
    }
}
