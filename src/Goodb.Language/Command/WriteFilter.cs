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
    /// The conditions, all of which apply; null where one of them cannot be translated, so that no command is written
    /// without it. The reason is reported through <paramref name="scope"/>, or with the schema.
    /// </summary>
    /// <param name="command">The update or the delete.</param>
    /// <param name="terminal">The last command of the mutation, which has its parameters.</param>
    /// <param name="scope">The names of the command.</param>
    /// <param name="nonNegative">Takes the caller's values that must not be negative.</param>
    /// <param name="diagnostics">Where what is wrong is reported.</param>
    /// <param name="qualifyRoot">Whether every column of the row is written with its alias.</param>
    public static IReadOnlyList<SqlExpr>? Translate(
        CommandModel command,
        CommandModel terminal,
        UnitScope scope,
        List<QueryParameter> nonNegative,
        List<DiagnosticInfo> diagnostics,
        bool qualifyRoot = false
    )
    {
        List<QueryParameter> parameters = [.. terminal.DeclaredParameters];
        var translator = new PredicateTranslator(scope);
        var own = new List<SqlExpr>();
        var related = new List<SqlExpr>();
        var isWhole = true;

        var existence = command.Filters.Any(x => HoldsQuery(x.Condition))
            ? new ExistenceQueries(scope, command, terminal, diagnostics)
            : null;

        scope.Existence = existence;

        foreach (var clause in command.Filters)
        {
            var errorsBefore = scope.Errors;
            CheckWhen(clause, scope, parameters);

            foreach (var condition in clause.Condition.Conjuncts())
            {
                var holdsQuery = HoldsQuery(condition);
                var navigates = !holdsQuery && scope.Navigates(condition);

                // Next to a joined source, or inside a query, a bare column name could mean either row.
                scope.QualifiesRoot = qualifyRoot || navigates || holdsQuery;

                if (translator.Condition(condition) is not { } translated)
                {
                    isWhole = false;
                    continue;
                }

                // What a query inside reads through a reference is joined there; only the joins around it count.
                var isRelated = navigates || (holdsQuery && ReadsJoin(translated, scope));
                (isRelated ? related : own).Add(translated);
            }

            // A condition that is wrong already is reported for what is wrong with it.
            if (scope.Errors == errorsBefore)
            {
                RowConditions.Require(clause, scope);
            }
        }

        scope.QualifiesRoot = false;
        scope.Existence = null;

        if (existence is not null)
        {
            nonNegative.AddRange(
                existence.NonNegative.Where(x => nonNegative.All(y => y.Name != x.Name))
            );

            isWhole &= !existence.IsUnreadable;
        }

        if (!isWhole)
        {
            return null;
        }

        if (related.Count > 0)
        {
            own.Add(
                new ExistsExpr([.. scope.Joins], [.. SharedPartGuards.WithoutNeedless(related, [])])
            );
        }

        return SharedPartGuards.WithoutNeedless(own, []);
    }

    private static bool HoldsQuery(Expression condition) =>
        condition.DescendantsAndSelf().Any(x => x is SubqueryExpression);

    private static bool ReadsJoin(SqlExpr condition, UnitScope scope)
    {
        var joined = new HashSet<string>(
            scope.Joins.Select(x => x.Target.Alias).OfType<string>(),
            System.StringComparer.Ordinal
        );

        return joined.Count > 0 && SqlRewriter.Reads(condition).Any(joined.Contains);
    }

    private static void CheckWhen(
        WhereClause clause,
        UnitScope scope,
        IReadOnlyList<QueryParameter> parameters
    ) => WhereClauses.CheckGuards(clause.When, scope, parameters, isOfQuery: false);
}
