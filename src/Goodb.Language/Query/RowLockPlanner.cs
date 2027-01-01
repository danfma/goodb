using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>Holds the row lock of a query to its rules, and says which sources it locks (059).</summary>
internal sealed class RowLockPlanner(UnitScope scope, PlanningContext context)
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

        if (query.Body.ReadsQueries)
        {
            Refuse(clause.Location, "its rows are those of other queries, and none of a table");
        }

        // One in a 'let' before the 'from' (107) is none of these rows.
        var aggregate = query
            .Body.WrittenInLoop.SelectMany(x => x.DescendantsAndSelf())
            .OfType<AggregateCallExpression>()
            .FirstOrDefault(scope.IsRowAggregate);

        if (aggregate is not null)
        {
            Refuse(
                aggregate.Location,
                IsOfWhere(aggregate)
                    ? $"it has a query in its 'where' ('{aggregate.Name}')"
                    : $"it has the aggregate '{aggregate.Name}'"
            );
        }

        foreach (var refusal in RowLockRefusals.Of(query.Body.Clauses))
        {
            Refuse(clause.Location, refusal);
        }

        RefuseViews(clause);

        return new SqlRowLock(
            clause.Strength,
            new EquatableArray<string>([.. Aliases(clause)]),
            clause.Wait
        );
    }

    // PostgreSQL would lock the rows of what the view reads, which the text of the query does not show (099).
    private void RefuseViews(LockClause clause)
    {
        var locked =
            clause.Of.Count > 0
                ? clause.Of.Select(x => (Row: x.Text, x.Location))
                : [(Row: query.Alias, clause.Location)];

        foreach (var (row, location) in locked)
        {
            if (scope.Row(row)?.Entity.Model is { IsView: true } view)
            {
                Refuse(
                    location,
                    view.IsExternal
                        ? $"'{view.Name}' is a view that this project does not make, and its rows are not locked"
                        : $"'{view.Name}' is a view; lock the rows of the entities that it reads"
                );
            }
        }
    }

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

    private bool IsOfWhere(AggregateCallExpression aggregate) =>
        query
            .Body.Clauses.OfType<WhereClause>()
            .SelectMany(x => x.Expressions)
            .SelectMany(x => x.DescendantsAndSelf())
            .Any(x => ReferenceEquals(x, aggregate));

    private void Refuse(LocationInfo location, string problem) =>
        context.Report(DiagnosticDescriptors.QueryCannotLock, location, problem);
}
