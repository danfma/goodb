using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>Holds the row lock of a query to its rules, and says which sources it locks (059).</summary>
internal sealed class RowLockPlanner(UnitScope scope, PlanningContext context, QueryStages stages)
{
    private readonly QueryModel query = context.Query;

    /// <summary>The lock of the SELECT; what is wrong with it is reported.</summary>
    public SqlRowLock Plan(LockClause clause)
    {
        if (context.RunsOnSqliteAlone)
        {
            context.Report(DiagnosticDescriptors.RowLockWithoutDatabase, clause.Location);
        }

        if (query.Body.Select.Distinct)
        {
            Refuse(clause.Location, "'select distinct' gives rows that are none of a table");
        }

        var aggregate = query.Body.Expressions.OfType<CallExpression>().FirstOrDefault(IsAggregate);

        if (aggregate is not null)
        {
            Refuse(aggregate.Location, $"it has the aggregate '{aggregate.Method}'");
        }

        // PostgreSQL locks the rows that OFFSET passes over, which are none of the page.
        if (query.Body.Clauses.Any(x => x is SkipClause))
        {
            Refuse(clause.Location, "PostgreSQL also locks the rows that 'skip' passes over");
        }

        if (stages.All.Skip(1).Any())
        {
            Refuse(clause.Location, "its rows are filtered, joined or ordered after a page");
        }

        return new SqlRowLock(
            clause.Strength,
            new EquatableArray<string>([.. Aliases(clause)]),
            clause.Wait
        );
    }

    // The values that a column holds are counted in the row itself, which has no other row to read.
    private bool IsAggregate(CallExpression call) =>
        CollectionMethods.Contains(call.Method)
        && (!scope.IsValueCollection(call.Receiver) || scope.IsReadValues(call.Receiver));

    private List<string> Aliases(LockClause clause)
    {
        if (clause.Of.Count == 0)
        {
            return [query.Alias];
        }

        var aliases = new List<string>();

        foreach (var name in clause.Of)
        {
            var join = query
                .Body.Clauses.OfType<JoinClause>()
                .FirstOrDefault(x => x.Alias == name.Text);

            if (Problem(name.Text, join, aliases) is { } problem)
            {
                context.Report(
                    DiagnosticDescriptors.UnlockableName,
                    name.Location,
                    name.Text,
                    problem
                );
            }
            // A join that was refused has no row, and that is said of the join.
            else if (scope.Row(name.Text) is { } row)
            {
                context.Names?.Add(name.Location, name.Text, NameKind.RowAlias, row.Declaration);
                aliases.Add(row.SqlAlias);
            }
        }

        return aliases;
    }

    private string? Problem(string name, JoinClause? join, List<string> aliases)
    {
        if (name != query.Alias && join is null)
        {
            return "it is no row of 'from' or of a 'join'";
        }

        if (join is { IsLeft: true })
        {
            return "a 'left join' may find no row, and PostgreSQL does not lock that side of it";
        }

        return scope.Row(name) is { } row && aliases.Contains(row.SqlAlias)
            ? "it is named twice"
            : null;
    }

    private void Refuse(LocationInfo location, string problem) =>
        context.Report(DiagnosticDescriptors.QueryCannotLock, location, problem);
}
