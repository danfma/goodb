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
        RowSymbol? row = null
    )
    {
        var conditions = new List<SqlExpr>();

        foreach (var clause in clauses)
        {
            var group = new[] { clause }
                .Concat(clause.Alternatives)
                .Select(x => Translate(x, clause, scope, parameters, row))
                .OfType<SqlExpr>()
                .ToList();

            if (group.Count > 0)
            {
                conditions.Add(group.Count > 1 ? new AnyOfExpr([.. group]) : group[0]);
            }
        }

        return conditions;
    }

    // One clause of those that 'first' begins; null where it was reported.
    private static SqlExpr? Translate(
        WhereClause clause,
        WhereClause first,
        UnitScope scope,
        IReadOnlyList<QueryParameter> parameters,
        RowSymbol? row
    )
    {
        var errorsBefore = scope.Errors;
        var guards = CheckGuards(clause.When, scope, parameters);
        var words = ReferenceEquals(clause, first) ? "where " : "or where ";

        var condition = Read(
            new OmissibleClause(
                words + clause.ConditionText,
                guards,
                [.. OwnParameters(clause.Condition, scope)],
                [.. OwnParameters(clause.Condition, scope, isValueNeeded: true)]
            ),
            clause.When,
            scope,
            parameters,
            () => new PredicateTranslator(scope).Condition(clause.Condition)
        );

        // A condition that is wrong already is reported for what is wrong with it.
        if (scope.Errors == errorsBefore)
        {
            RowConditions.Require(clause, scope, row);
        }

        return condition is not null && guards.Count > 0
            ? new ConditionalExpr(condition, [.. guards])
            : condition;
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
            if (
                clause.IsValueNeeded(omitted.Name)
                && !scope.IsGuarded(omitted.Name)
                && !scope.IsShown(omitted.Name)
            )
            {
                clause.Needs(omitted.Name);
            }
        }
    }

    // The filters and the page of a query in parentheses have a 'when' of their own, and are checked by themselves (102).
    // The clause that holds the query is asked for what the rest of it reads, save in a query without 'from', whose results
    // take a missing value anywhere.
    private static IEnumerable<ParameterExpression> OwnParameters(
        Expression expression,
        UnitScope scope,
        bool isValueNeeded = false
    )
    {
        if (expression is ParameterExpression parameter)
        {
            yield return parameter;
        }

        // The left of '??', what 'is null' asks for, and what a condition shows to be there say what a missing value is.
        var children = expression switch
        {
            SubqueryExpression when scope.Unit.WithoutFrom => [],
            SubqueryExpression query => query.PartsWithoutWhen,
            NullTestExpression when isValueNeeded => [],
            CoalesceExpression x when isValueNeeded => [x.Right],
            _ => expression.Children,
        };

        foreach (var child in children)
        {
            var shown = ShownPresence.To(child, expression);

            foreach (var nested in OwnParameters(child, scope, isValueNeeded))
            {
                if (!isValueNeeded || !shown.Contains(nested.Name))
                {
                    yield return nested;
                }
            }
        }
    }
}
