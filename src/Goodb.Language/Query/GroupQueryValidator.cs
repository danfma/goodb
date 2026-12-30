using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Validates clauses, selections, and nested aggregate/subquery restrictions for queries over a group
/// (<c>from x in g …</c>) inside aggregate functions (087).
/// </summary>
internal sealed class GroupQueryValidator(UnitScope scope, PlanningContext context)
{
    /// <summary>Checks structural clause restrictions on <paramref name="query"/> before entering the element scope.</summary>
    public bool CheckClauses(AggregateCallExpression call, QueryBlockModel query, GroupSymbol group)
    {
        if (query.Lock is not null)
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                query.Lock.Location,
                $"a row lock is not supported inside a query over group '{group.Name}'"
            );

            return false;
        }

        foreach (var clause in query.Clauses)
        {
            if (clause is WhereClause where)
            {
                if (where.When.Count > 0)
                {
                    scope.Report(
                        DiagnosticDescriptors.UnsupportedGroupQueryClause,
                        where.When[0].Location,
                        $"'when' is not supported inside a query over group '{group.Name}'"
                    );

                    return false;
                }

                continue;
            }

            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                ClauseLocation(clause, query.Location),
                $"'{ClauseName(clause)}' is not supported inside a query over group '{group.Name}'; only 'where' and 'select' are allowed"
            );

            return false;
        }

        if (query.Select.Distinct && call.Kind != AggregateKind.Count)
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                query.Location,
                $"'select distinct' over group '{group.Name}' is only supported inside 'count(…)'"
            );

            return false;
        }

        if (query.Select.Into is { } into)
        {
            context.Report(DiagnosticDescriptors.IntoThatBuildsNothing, into.Location);

            return false;
        }

        foreach (var expression in query.Expressions)
        {
            WhereClauses.RefuseOptional(
                expression,
                "group",
                scope,
                context.Query.DeclaredParameters
            );
        }

        return true;
    }

    /// <summary>
    /// Rejects nested subqueries and row-level aggregates inside <paramref name="query"/> after its element alias has
    /// been declared, while still allowing scalar column-collection <c>count(x.tags)</c> (037, 087).
    /// </summary>
    public bool CheckNoNestedRowAggregates(QueryBlockModel query, GroupSymbol group)
    {
        var hasForbidden = query.Expressions.Any(x =>
            x is SubqueryExpression
            || (x is AggregateCallExpression call && scope.IsRowAggregate(call))
        );

        if (!hasForbidden)
        {
            return true;
        }

        scope.Report(
            DiagnosticDescriptors.UnsupportedGroupQueryClause,
            query.Location,
            $"a query over group '{group.Name}' cannot contain a nested query or aggregate"
        );

        return false;
    }

    /// <summary>
    /// Mirrors <see cref="CollectionPlanner.CheckSelected"/> so unknown members or invalid shapes in
    /// <c>count</c>/<c>any</c> over a group fail at build time without leaving unused joins or binds behind.
    /// </summary>
    public bool ValidateSelectedForRowCount(QueryBlockModel query, GroupSymbol group)
    {
        var errorsBefore = context.Errors;
        var select = query.Select;

        foreach (var field in select.Projection)
        {
            var location = field.Location ?? query.Location;

            var path = new NameExpression(
                [new NameSegment(query.Alias, location), new NameSegment(field.Name, location)],
                location
            );

            ValidateDiscardedRead(path, group.Name);
        }

        if (select.Shape is { } shape)
        {
            if (group.Payload is GroupRowPayload.OfRow ofRow)
            {
                new ShapeValidator(
                    context.Query.Name,
                    context.Entities,
                    context.Diagnostics,
                    context.Names
                ).Validate(shape.Nodes, ofRow.Row.Entity, recordType: null, isElement: true);
            }
            else
            {
                scope.Report(
                    DiagnosticDescriptors.InvalidGroupScopeUse,
                    query.Location,
                    $"cannot select an entity shape over grouped members '{query.Alias}'"
                );
            }
        }

        if (select.Value is { } valueExpr)
        {
            if (
                !(
                    valueExpr.Unwrapped is NameExpression { Segments.Count: 1 } single
                    && single.Segments[0].Text == query.Alias
                )
            )
            {
                ValidateDiscardedRead(valueExpr, group.Name);
            }
        }
        else if (select.Composition is { } composition)
        {
            foreach (var member in composition.Members)
            {
                ValidateDiscardedRead(member.Value, group.Name);
            }
        }

        return context.Errors == errorsBefore;
    }

    /// <summary>Reports <c>ORM618</c> when a translated group-query operand contains a nested aggregate or subquery.</summary>
    public bool RejectNestedAggregateOrSubquery(
        SqlExpr expr,
        LocationInfo location,
        string groupName
    )
    {
        if (SqlInspect.ContainsAggregate(expr))
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                location,
                $"cannot reference a group aggregate inside a query over group '{groupName}'"
            );

            return true;
        }

        if (SqlInspect.ContainsSubquery(expr))
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                location,
                $"cannot reference a subquery or aggregate inside a query over group '{groupName}'"
            );

            return true;
        }

        return false;
    }

    private void ValidateDiscardedRead(Expression expression, string groupName)
    {
        var checkpoint = scope.Checkpoint();
        var joins = scope.Joins;
        scope.Joins = [];

        try
        {
            if (new PredicateTranslator(scope).ReadWhole(expression) is { } operand)
            {
                foreach (var part in operand.Key?.Parts ?? [operand])
                {
                    if (RejectNestedAggregateOrSubquery(part.Sql, expression.Location, groupName))
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            scope.Forget(checkpoint);
            scope.Joins = joins;
        }
    }

    private static string ClauseName(QueryClause clause) =>
        clause switch
        {
            JoinClause => "join",
            LetClause => "let",
            OrderClause => "order by",
            SkipClause => "skip",
            TakeClause => "take",
            GroupClause => "group",
            PickClause => "pick",
            _ => "clause",
        };

    private static LocationInfo ClauseLocation(QueryClause clause, LocationInfo fallback) =>
        clause switch
        {
            JoinClause x => x.Location,
            LetClause x => x.Location,
            SkipClause x => x.Bound.Location,
            TakeClause x => x.Bound.Location,
            PickClause x => x.Bound.Location,
            GroupClause x => x.Location,
            OrderClause x when x.Terms.Count > 0 => x.Terms[0].Key.Location,
            _ => fallback,
        };
}
