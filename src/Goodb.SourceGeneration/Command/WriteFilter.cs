using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// The <c>WHERE</c> of an <c>update</c> or <c>delete</c>. Conditions on the row's own members stay as they are;
/// those that reach another entity are read by one subquery correlated with the row, so that a join never multiplies
/// or drops it.
/// </summary>
internal static class WriteFilter
{
    /// <summary>
    /// The conditions, all of which apply. A condition that cannot be translated is reported through
    /// <paramref name="scope"/> and left out, so the caller must not write the command after a report.
    /// </summary>
    public static IReadOnlyList<SqlExpr> Translate(
        IEnumerable<WhereClause> clauses,
        UnitScope scope,
        EquatableArray<QueryParameter> parameters
    )
    {
        var translator = new PredicateTranslator(scope);
        var own = new List<SqlExpr>();
        var related = new List<SqlExpr>();

        foreach (var clause in clauses)
        {
            var errorsBefore = scope.Errors;
            CheckWhen(clause, scope, parameters);

            foreach (var condition in Conjuncts(clause.Condition))
            {
                var navigates = scope.Navigates(condition);

                // Next to a joined source, a bare column name could mean either row.
                scope.QualifiesRoot = navigates;

                if (translator.Condition(condition) is { } translated)
                {
                    (navigates ? related : own).Add(translated);
                }
            }

            // A condition that is wrong already is reported for what is wrong with it.
            if (scope.Errors == errorsBefore)
            {
                RowConditions.Require(clause, scope);
            }
        }

        if (related.Count > 0)
        {
            own.Add(new ExistsExpr(scope.Joins, related));
        }

        return own;
    }

    private static void CheckWhen(
        WhereClause clause,
        UnitScope scope,
        EquatableArray<QueryParameter> parameters
    ) =>
        WhereClauses.CheckGuards(
            clause.When,
            clause.Condition.DescendantsAndSelf().OfType<ParameterExpression>(),
            "where " + clause.ConditionText,
            scope,
            parameters
        );

    private static IEnumerable<Expression> Conjuncts(Expression expression) =>
        expression is LogicalExpression { Operator: LogicalOperator.And } and
            ? Conjuncts(and.Left).Concat(Conjuncts(and.Right))
            : [expression];
}
