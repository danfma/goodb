using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Holds the row locks of a query to their rules, and says which sources they lock (059, 121).</summary>
internal sealed class RowLockPlanner(UnitScope scope, PlanningContext context, QueryStages stages)
{
    private readonly QueryModel query = context.Query;

    /// <summary>
    /// The locks of the SELECT; what is wrong with them is reported. What their paths lead to is joined in the stage that
    /// chooses the rows, so they are planned before the stages are put together.
    /// </summary>
    public EquatableArray<SqlRowLock> Plan(IReadOnlyList<LockClause> clauses)
    {
        if (context.RunsOnSqliteAlone)
        {
            context.Report(DiagnosticDescriptors.RowLockWithoutDatabase, clauses[0].Location);
        }

        RefuseQuery(clauses[0].Location);

        // Their rows are none of a table, which is said.
        return query.Body.ReadsQueries ? [] : Together(Locked(clauses));
    }

    private void RefuseQuery(LocationInfo location)
    {
        if (query.Body.Select.Distinct)
        {
            Refuse(location, "'select distinct' gives rows that are none of a table");
        }

        if (query.Body.ReadsQueries)
        {
            Refuse(location, "its rows are those of other queries, and none of a table");
        }

        // One in a 'let' before the 'from' (107) is none of these rows.
        var aggregate = query
            .Body.WrittenInLoop.SelectMany(x => x.DescendantsAndSelf())
            .OfType<AggregateCallExpression>()
            .FirstOrDefault(x => scope.IsRowAggregate(x) && !AsksOtherRows(x));

        if (aggregate is not null)
        {
            Refuse(
                aggregate.Location,
                IsOfWhere(aggregate)
                    ? $"it has '{aggregate.Name}' in its 'where', where only 'any' and 'all' may ask about other rows"
                    : $"it has the aggregate '{aggregate.Name}'"
            );
        }

        foreach (var refusal in RowLockRefusals.Of(query.Body.Clauses))
        {
            Refuse(location, refusal);
        }
    }

    private List<(LockClause Clause, string Alias)> Locked(IReadOnlyList<LockClause> clauses)
    {
        // A path is joined beside the conditions, in the block that chooses the rows.
        scope.Joins = stages.Current.FilterJoins;

        var rows = new LockedRows(scope, context, [.. stages.InOrder]);
        var locked = new List<(LockClause Clause, string Alias)>();

        foreach (var clause in clauses)
        {
            if (AliasOf(clause) is not { } alias)
            {
                continue;
            }

            var earlier = locked.FirstOrDefault(x => rows.AreOne(x.Alias, alias)).Clause;

            if (earlier is null)
            {
                locked.Add((clause, alias));
            }
            else
            {
                Unlockable(
                    clause,
                    clause.Row[0].Location,
                    earlier.Path == clause.Path
                        ? "it is locked twice; write one 'lock' for it, with the stronger of the two"
                        : $"it is the row of '{earlier.Path}', which is locked already; write one 'lock' for it, with the stronger of the two"
                );
            }
        }

        return locked;
    }

    // The alias of the row in the statement, with the joins that lead to it. Null after reporting why it is not locked.
    private string? AliasOf(LockClause clause)
    {
        var first = clause.Row[0];

        var join = query
            .Body.Clauses.OfType<JoinClause>()
            .FirstOrDefault(x => x.Alias == first.Text);

        if (first.Text != query.Alias && join is null)
        {
            return Unlockable(
                clause,
                first.Location,
                $"'{first.Text}' is no row of 'from' or of a 'join'"
            );
        }

        if (join is { IsLeft: true })
        {
            return Unlockable(
                clause,
                first.Location,
                "a 'left join' may find no row, and PostgreSQL does not lock that side of it"
            );
        }

        // A join that was refused has no row, and that is said of the join.
        if (scope.Row(first.Text) is not { } row)
        {
            return null;
        }

        scope.Say(first, row);

        if (!scope.CheckConditionalAccess(clause.Row, row) || Hops(clause, row) is not { } path)
        {
            return null;
        }

        if (path.Last.Model is { IsView: true } view)
        {
            Refuse(
                clause.Row[clause.Row.Count - 1].Location,
                view.IsExternal
                    ? $"'{view.Name}' is a view that this project does not make, and its rows are not locked"
                    : $"'{view.Name}' is a view; lock the rows of the entities that it reads"
            );

            return null;
        }

        return scope.AddNavigationJoins(path.Hops, row, first.Location);
    }

    private (List<NavigationHop> Hops, CatalogEntity Last)? Hops(LockClause clause, RowSymbol row)
    {
        var hops = new List<NavigationHop>();
        var owner = row.Entity;

        foreach (var segment in clause.Row.Skip(1))
        {
            var reference = owner.Model.References.FirstOrDefault(x => x.Name == segment.Text);

            if (ProblemOf(segment.Text, reference, owner) is { } problem)
            {
                Unlockable(clause, segment.Location, problem);

                return null;
            }

            context.Names?.Add(
                segment.Location,
                segment.Text,
                NameKind.Member,
                reference!.DeclaredAt
            );

            // What the reference leads to is refused with the schema.
            if (context.Entities.Target(owner, reference!) is not { } target)
            {
                context.IsUnreadable = true;

                return null;
            }

            hops.Add(
                new NavigationHop(
                    reference!,
                    target.Model,
                    target.DefaultSchema,
                    context.Entities.ColumnsOf(owner, reference!, context.Convention)
                )
            );

            owner = target;
        }

        return (hops, owner);
    }

    private string? Unlockable(LockClause clause, LocationInfo location, string problem)
    {
        context.Report(DiagnosticDescriptors.UnlockableName, location, clause.Path, problem);

        return null;
    }

    // 'any' and 'all' of a condition are an EXISTS, which leaves the rows of the query those of its tables.
    private bool AsksOtherRows(AggregateCallExpression call) =>
        call.Kind is AggregateKind.Any or AggregateKind.All && IsOfWhere(call);

    private bool IsOfWhere(AggregateCallExpression aggregate) =>
        query
            .Body.Clauses.OfType<WhereClause>()
            .SelectMany(x => x.Expressions)
            .SelectMany(x => x.DescendantsAndSelf())
            .Any(x => ReferenceEquals(x, aggregate));

    private void Refuse(LocationInfo location, string problem) =>
        context.Report(DiagnosticDescriptors.QueryCannotLock, location, problem);

    // One clause of PostgreSQL takes several rows, where nothing but the row differs (121 FR-006).
    private static EquatableArray<SqlRowLock> Together(
        IEnumerable<(LockClause Clause, string Alias)> locked
    )
    {
        var locks = new List<SqlRowLock>();

        foreach (var (clause, alias) in locked)
        {
            var last = locks.LastOrDefault();

            if (last is not null && last.Purpose == clause.Purpose && last.Wait == clause.Wait)
            {
                locks[locks.Count - 1] = last with { Aliases = [.. last.Aliases, alias] };
            }
            else
            {
                locks.Add(new SqlRowLock(clause.Purpose, [alias], clause.Wait));
            }
        }

        return [.. locks];
    }

    private static string? ProblemOf(string name, ReferenceModel? reference, CatalogEntity owner) =>
        reference switch
        {
            null => $"'{name}' is no reference of '{owner.Model.Name}'",
            { Kind: not ReferenceKind.Ref } =>
                $"'{name}' is a collection, and a lock takes one row; lock its rows in a query of their own",
            { IsRequired: false } =>
                $"'{name}' is optional, so there may be no row, and PostgreSQL does not lock that side of a join",
            _ => null,
        };
}
