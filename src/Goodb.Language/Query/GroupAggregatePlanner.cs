using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Translates aggregate function calls over a group (<c>count(g)</c>, <c>any(g)</c>, <c>sum(from x in g …)</c>,
/// <c>count(from x in g where … select distinct …)</c>) into grouped SQL aggregates with <c>FILTER (WHERE …)</c>
/// (087).
/// </summary>
internal sealed class GroupAggregatePlanner(UnitScope scope, PlanningContext context)
{
    private readonly GroupQueryValidator _validator = new(scope, context);

    /// <summary>
    /// Handles aggregate calls targeting a group. Returns <see langword="true"/> in <c>Handled</c> whenever the call
    /// targets a group.
    /// </summary>
    public (bool Handled, Operand? Value) TryRead(AggregateCallExpression call)
    {
        if (
            call.Argument.Unwrapped is NameExpression { Segments.Count: 1 } single
            && scope.Group(single.Segments[0].Text) is { } bareGroup
        )
        {
            return (true, ReadBareGroup(call, single.Segments[0], bareGroup));
        }

        if (
            call.Argument.Unwrapped is NameExpression { Segments.Count: 2 } memberPath
            && scope.Group(memberPath.Segments[0].Text) is { } memberGroup
        )
        {
            return (true, RefuseGroupMemberAggregate(call, memberPath, memberGroup));
        }

        if (
            call.Argument.Unwrapped is SubqueryExpression
            {
                IsOfAggregate: true,
                Query: { IsGroupSource: true } query
            }
        )
        {
            return (true, ReadGroupQuery(call, query));
        }

        return (false, null);
    }

    private Operand? ReadBareGroup(
        AggregateCallExpression call,
        NameSegment segment,
        GroupSymbol group
    )
    {
        context.Names?.Add(segment.Location, segment.Text, NameKind.GroupAlias, group.Declaration);

        if (call.Kind == AggregateKind.Count)
        {
            return FinalizeAggregate(
                new Operand(
                    new AggregateExpr(AggregateFunction.Count, null, GoodbType.Int, GoodbType.Int)
                    {
                        GroupAlias = group.Name,
                    },
                    GoodbType.Int
                ),
                groupJoins: [],
                group,
                call
            );
        }

        if (call.Kind == AggregateKind.Any)
        {
            return FinalizeAggregate(
                new Operand(
                    new AggregateExpr(AggregateFunction.Any, null, GoodbType.Int, GoodbType.Bool)
                    {
                        GroupAlias = group.Name,
                    },
                    GoodbType.Bool
                ),
                groupJoins: [],
                group,
                call
            );
        }

        var expected = call.Kind == AggregateKind.All ? "a Bool condition" : "one value";

        scope.Report(
            DiagnosticDescriptors.InvalidAggregateArgument,
            call.Location,
            $"'{call.Name}' takes a query that selects {expected}, as in '{call.Name}(from {scope.NameOfNewRow()} in {group.Name} select …)'"
        );

        return null;
    }

    private Operand? RefuseGroupMemberAggregate(
        AggregateCallExpression call,
        NameExpression path,
        GroupSymbol group
    )
    {
        var member = path.Segments[1].Text;

        if (group.Keys.ContainsKey(member))
        {
            scope.Report(
                DiagnosticDescriptors.InvalidAggregateArgument,
                call.Location,
                $"'{call.Name}' takes a collection or a query, not '{path.Path}'; write '{call.Name}(from {scope.NameOfNewRow()} in {group.Name} select …)'"
            );

            return null;
        }

        var row = scope.NameOfNewRow();

        scope.Report(
            DiagnosticDescriptors.AggregateWithoutGroup,
            call.Location,
            $"'{call.Name}({path.Path})' is not supported; write '{call.Name}(from {row} in {group.Name} select {row}.{member})'"
        );

        return null;
    }

    private Operand? ReadGroupQuery(AggregateCallExpression call, QueryBlockModel query)
    {
        var source = query.SourceSegments[0];

        if (scope.Group(source.Text) is not { } group)
        {
            return null;
        }

        context.Names?.Add(source.Location, source.Text, NameKind.GroupAlias, group.Declaration);

        // The rows of 'group' were refused, and nothing is known of what it holds.
        if (group.Payload is null)
        {
            return null;
        }

        if (NamesBeforeGroup.RefusalOfRow(group, query) is { } refusal)
        {
            scope.Report(DiagnosticDescriptors.InvalidGroupScopeUse, query.Location, refusal);

            return null;
        }

        if (!_validator.CheckClauses(call, query, group))
        {
            return null;
        }

        var callerJoins = scope.Joins;
        var groupJoins = new List<SqlJoin>();
        var outer = scope.EnterGroupAggregate(group.BlockDepth, groupJoins);

        try
        {
            return TranslateGroupQuery(call, query, group, groupJoins, callerJoins);
        }
        finally
        {
            scope.Leave(outer);
        }
    }

    private Operand? TranslateGroupQuery(
        AggregateCallExpression call,
        QueryBlockModel query,
        GroupSymbol group,
        List<SqlJoin> groupJoins,
        List<SqlJoin> callerJoins
    )
    {
        DeclareGroupElement(query, group.Payload!);

        if (!_validator.CheckNoNestedRowAggregates(query, group))
        {
            return null;
        }

        var errorsBefore = context.Errors;
        var filter = ReadFilter(query);

        if (context.Errors > errorsBefore)
        {
            return null;
        }

        if (
            filter is not null
            && _validator.RejectNestedAggregateOrSubquery(filter, query.Location, group.Name)
        )
        {
            return null;
        }

        var translated = call.Kind switch
        {
            AggregateKind.Count => GroupCount(call, query, group, filter),
            AggregateKind.Any => GroupAny(query, group, filter),
            AggregateKind.All => GroupAll(call, query, group, filter),
            _ => GroupSummary(call, query, group, filter),
        };

        if (
            translated is null
            || FinalizeAggregate(translated, groupJoins, group, call) is not { } finalized
        )
        {
            return null;
        }

        AttachGroupJoins(group, groupJoins, callerJoins);

        return finalized;
    }

    // Joins created when evaluating an aggregate from a later stage or nested collection belong to the grouped stage
    // itself so the hoisted aggregate can read them from the grouped FROM clause.
    private void AttachGroupJoins(
        GroupSymbol group,
        List<SqlJoin> groupJoins,
        List<SqlJoin> callerJoins
    )
    {
        if (group.Stage.IsClosed || scope.BlockDepth != group.BlockDepth)
        {
            scope.AddGroupFilterJoins(group.Stage, groupJoins);
        }
        else
        {
            callerJoins.AddRange(groupJoins);
        }
    }

    private void DeclareGroupElement(QueryBlockModel query, GroupRowPayload payload)
    {
        switch (payload)
        {
            case GroupRowPayload.OfRow ofRow:
                scope.Declare(ofRow.Row with { Name = query.Alias, Declaration = query.Location });
                break;

            case GroupRowPayload.OfFields ofFields:
                scope.Declare(new GroupShapeRow(query.Alias, query.Location, ofFields.Fields));

                context.Names?.Describe(
                    query.Location,
                    "{ "
                        + string.Join(
                            ", ",
                            ofFields.Fields.Values.Select(x =>
                                $"{x.Name}: {x.Value.TypeDescription}"
                            )
                        )
                        + " }"
                );

                break;
        }
    }

    private SqlExpr? ReadFilter(QueryBlockModel query)
    {
        var filters = query.Clauses.OfType<WhereClause>().ToList();

        if (filters.Count == 0)
        {
            return null;
        }

        var translated = WhereClauses.Translate(
            filters,
            scope,
            [.. context.Query.DeclaredParameters]
        );

        return Conjoin(translated);
    }

    private Operand? GroupCount(
        AggregateCallExpression call,
        QueryBlockModel query,
        GroupSymbol group,
        SqlExpr? filter
    )
    {
        if (query.Select.Distinct)
        {
            return GroupDistinctCount(call, query, group, filter);
        }

        if (query.HasSelect && !_validator.ValidateSelectedForRowCount(query, group))
        {
            return null;
        }

        return new Operand(
            new AggregateExpr(AggregateFunction.Count, null, GoodbType.Int, GoodbType.Int)
            {
                Filter = filter,
                GroupAlias = group.Name,
            },
            GoodbType.Int
        );
    }

    private Operand? GroupDistinctCount(
        AggregateCallExpression call,
        QueryBlockModel query,
        GroupSymbol group,
        SqlExpr? filter
    )
    {
        if (query.Select.Value is { } valueExpr)
        {
            return GroupDistinctValue(valueExpr, query.Alias, group.Name, filter);
        }

        if (query.Select.Composition is { Members.Count: > 0 } composition)
        {
            return GroupDistinctComposition(composition, group.Name, filter);
        }

        if (query.Select.Projection.Count > 0)
        {
            return GroupDistinctProjection(query, group.Name, filter);
        }

        scope.Report(
            DiagnosticDescriptors.InvalidAggregateArgument,
            call.Location,
            "'select distinct' inside 'count' over a group must select a value, reference, or shape"
        );

        return null;
    }

    private Operand? GroupDistinctValue(
        Expression valueExpr,
        string elementAlias,
        string groupName,
        SqlExpr? filter
    )
    {
        if (
            valueExpr.Unwrapped is NameExpression { Segments.Count: 1 } single
            && single.Segments[0].Text == elementAlias
        )
        {
            scope.Report(
                DiagnosticDescriptors.InvalidAggregateArgument,
                valueExpr.Location,
                "'select distinct' inside 'count' over a group must select a value or reference, not the whole row"
            );

            return null;
        }

        return ReadDistinctOperand(valueExpr, groupName) is { } operand
            ? BuildDistinctCount([operand], filter, groupName)
            : null;
    }

    private Operand? GroupDistinctComposition(
        FreeComposition composition,
        string groupName,
        SqlExpr? filter
    )
    {
        var operands = new List<Operand>(composition.Members.Count);

        foreach (var member in composition.Members)
        {
            if (ReadDistinctOperand(member.Value, groupName) is not { } operand)
            {
                return null;
            }

            operands.Add(operand);
        }

        return BuildDistinctCount(operands, filter, groupName);
    }

    private Operand? GroupDistinctProjection(
        QueryBlockModel query,
        string groupName,
        SqlExpr? filter
    )
    {
        var operands = new List<Operand>(query.Select.Projection.Count);

        foreach (var member in query.Select.Projection)
        {
            var location = member.Location ?? query.Location;

            var path = new NameExpression(
                [new NameSegment(query.Alias, location), new NameSegment(member.Name, location)],
                location
            );

            if (ReadDistinctOperand(path, groupName) is not { } operand)
            {
                return null;
            }

            operands.Add(operand);
        }

        return BuildDistinctCount(operands, filter, groupName);
    }

    private Operand? ReadDistinctOperand(Expression valueExpr, string groupName)
    {
        if (new PredicateTranslator(scope).ReadWhole(valueExpr) is not { } operand)
        {
            return null;
        }

        if (
            (operand.Key?.Parts ?? [operand]).Any(part =>
                _validator.RejectNestedAggregateOrSubquery(part.Sql, valueExpr.Location, groupName)
            )
        )
        {
            return null;
        }

        if (operand.Key is null && !operand.Type.CanGroup)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidCollectionUse,
                valueExpr.Location,
                $"distinct values cannot be counted over {operand.TypeName}"
            );

            return null;
        }

        return operand;
    }

    private Operand? GroupAny(QueryBlockModel query, GroupSymbol group, SqlExpr? filter)
    {
        if (query.HasSelect && !_validator.ValidateSelectedForRowCount(query, group))
        {
            return null;
        }

        return new Operand(
            new AggregateExpr(AggregateFunction.Any, null, GoodbType.Int, GoodbType.Bool)
            {
                Filter = filter,
                GroupAlias = group.Name,
            },
            GoodbType.Bool
        );
    }

    private Operand? GroupAll(
        AggregateCallExpression call,
        QueryBlockModel query,
        GroupSymbol group,
        SqlExpr? filter
    )
    {
        if (!query.HasSelect || query.Select.Value is not { } conditionExpr)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidAggregateArgument,
                call.Location,
                "'all' takes a query that selects a Bool condition, as in 'all(from x in … select …)'"
            );

            return null;
        }

        if (AggregateOperands.AllCondition(scope, conditionExpr) is not { } operand)
        {
            return null;
        }

        if (
            _validator.RejectNestedAggregateOrSubquery(
                operand.Sql,
                conditionExpr.Location,
                group.Name
            )
        )
        {
            return null;
        }

        var allFilter = And(filter, new NotTrueExpr(operand.Sql));

        return new Operand(
            new AggregateExpr(AggregateFunction.All, null, GoodbType.Int, GoodbType.Bool)
            {
                Filter = allFilter,
                GroupAlias = group.Name,
            },
            GoodbType.Bool
        );
    }

    private Operand? GroupSummary(
        AggregateCallExpression call,
        QueryBlockModel query,
        GroupSymbol group,
        SqlExpr? filter
    )
    {
        if (!query.HasSelect || query.Select.Value is not { } valueExpr)
        {
            scope.Report(
                DiagnosticDescriptors.InvalidAggregateArgument,
                call.Location,
                $"'{call.Name}' takes a query that selects one value, as in '{call.Name}(from x in … select …)'"
            );

            return null;
        }

        var value = new PredicateTranslator(scope).Read(valueExpr);

        if (
            value is null
            || _validator.RejectNestedAggregateOrSubquery(value.Sql, valueExpr.Location, group.Name)
            || AggregateOperands.SummaryResultType(scope, call, value.Type) is not { } resultType
        )
        {
            return null;
        }

        var function = AggregateOperands.SummaryFunction(call.Kind);

        return new Operand(
            new AggregateExpr(function, PredicateTranslator.Output(value), value.Type, resultType)
            {
                Filter = filter,
                GroupAlias = group.Name,
            },
            resultType
        )
        {
            Absence =
                call.Kind == AggregateKind.Sum ? Absence.None : value.Absence | Absence.Possible,
            Converted = call.Kind is AggregateKind.Min or AggregateKind.Max ? value.CSharp : null,
            Scalar = call.Kind is AggregateKind.Min or AggregateKind.Max ? value.ScalarName : null,
        };
    }

    // When a post-group page has already closed the grouped stage, the aggregate runs inside that grouped stage and
    // is exported as a column so later stages read it across any number of intermediate page boundaries (087).
    private Operand? FinalizeAggregate(
        Operand operand,
        IReadOnlyList<SqlJoin> groupJoins,
        GroupSymbol group,
        AggregateCallExpression call
    )
    {
        var location = call.Location;

        if (!CheckHoistConstraints(operand, groupJoins, group, location))
        {
            return null;
        }

        if (!group.Stage.IsClosed)
        {
            return operand;
        }

        if (ReadsClosedStageValues(operand.Sql, group))
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                location,
                $"cannot reference a group aggregate or post-page 'let' inside an aggregate over group '{group.Name}'"
            );

            return null;
        }

        var exported = AsAsked(operand, call.AskedType);

        var exportName = scope.ExportGroupAggregate(
            group.Stage,
            PredicateTranslator.Output(exported),
            exported.Type,
            "__ga"
        );

        return exported.AsColumn(group.RootAlias, exportName);
    }

    private static Operand AsAsked(Operand operand, GoodbType? asked) =>
        asked is { } type
        && operand.Sql is AggregateExpr aggregate
        && aggregate.ComputedAs(type) is { } computed
            ? operand with
            {
                Sql = computed,
                Type = type,
                HasAskedType = true,
            }
            : operand;

    private bool CheckHoistConstraints(
        Operand operand,
        IReadOnlyList<SqlJoin> groupJoins,
        GroupSymbol group,
        LocationInfo location
    )
    {
        var requiresHoisting = group.Stage.IsClosed || scope.BlockDepth != group.BlockDepth;

        if (
            requiresHoisting
            && scope.BlockDepth != group.BlockDepth
            && ReadsNestedBlockAlias(operand.Sql, groupJoins, group.BlockDepth)
        )
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                location,
                $"cannot reference an alias from an enclosing nested query inside an aggregate over group '{group.Name}'"
            );

            return false;
        }

        if (group.BlockDepth > 0 && ReadsOnlyOuterBlockAliases(operand.Sql, group.BlockDepth))
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                location,
                $"an aggregate over group '{group.Name}' cannot depend solely on outer-query columns; read a member of the grouped rows or move the expression outside the aggregate"
            );

            return false;
        }

        if (
            requiresHoisting
            && scope.Guards.Count > 0
            && SqlInspect.Any(
                operand.Sql,
                x => x is ParamExpr p && scope.IsGuardedBind(p.Index),
                skipsSubqueries: false
            )
        )
        {
            var contextText = group.Stage.IsClosed
                ? "after 'skip' or 'take'"
                : "inside a nested query";

            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                location,
                $"cannot use a parameter that 'when' names inside an aggregate over group '{group.Name}' {contextText}"
            );

            return false;
        }

        return true;
    }

    private bool ReadsNestedBlockAlias(
        SqlExpr expr,
        IReadOnlyList<SqlJoin> groupJoins,
        int groupBlockDepth
    ) =>
        SqlRewriter
            .Reads(expr)
            .Concat(groupJoins.SelectMany(x => SqlRewriter.Reads(x.On)))
            .Any(x => scope.AliasDepth(x) > groupBlockDepth);

    // SQL binds an aggregate reading only outer-query columns (and none from its own FROM clause) to the outer query.
    private bool ReadsOnlyOuterBlockAliases(SqlExpr expr, int groupBlockDepth)
    {
        var reads = SqlRewriter.Reads(expr);

        return reads.Any(x => scope.AliasDepth(x) < groupBlockDepth)
            && !reads.Any(x => scope.AliasDepth(x) == groupBlockDepth);
    }

    private static bool ReadsClosedStageValues(SqlExpr expr, GroupSymbol group)
    {
        var laterAliases = group.Stages.ComputedAliasesAfter(group.Stage);

        return (laterAliases.Count > 0 && SqlRewriter.Reads(expr).Any(laterAliases.Contains))
            || SqlInspect.Any(
                expr,
                x =>
                    x is ColumnExpr c
                    && c.Alias == group.RootAlias
                    && group.Stage.HasExportedColumn(c.Column),
                skipsSubqueries: false
            );
    }

    private static Operand BuildDistinctCount(
        IReadOnlyList<Operand> operands,
        SqlExpr? filter,
        string groupAlias
    )
    {
        var parts = new List<Operand>();

        foreach (var operand in operands)
        {
            if (operand.Key is { } composite)
            {
                parts.AddRange(composite.Parts);
            }
            else
            {
                parts.Add(operand);
            }
        }

        if (parts.Count == 1)
        {
            var single = parts[0];

            return new Operand(
                new AggregateExpr(
                    AggregateFunction.Count,
                    PredicateTranslator.Output(single),
                    single.Type,
                    GoodbType.Int
                )
                {
                    Filter = filter,
                    GroupAlias = groupAlias,
                    IsDistinct = true,
                    DistinctIncludesNull = single.CanBeNull,
                },
                GoodbType.Int
            );
        }

        return new Operand(
            new AggregateExpr(AggregateFunction.Count, null, GoodbType.Int, GoodbType.Int)
            {
                Filter = filter,
                GroupAlias = groupAlias,
                IsDistinct = true,
                DistinctParts = new EquatableArray<SqlDistinctPart>([
                    .. parts.Select(x => new SqlDistinctPart(
                        PredicateTranslator.Output(x),
                        x.Type
                    )),
                ]),
            },
            GoodbType.Int
        );
    }

    private static SqlExpr? Conjoin(IReadOnlyList<SqlExpr> conditions)
    {
        if (conditions.Count == 0)
        {
            return null;
        }

        var combined = conditions[0];

        for (var i = 1; i < conditions.Count; i++)
        {
            combined = new LogicalExpr(LogicalOperator.And, combined, conditions[i]);
        }

        return combined;
    }

    private static SqlExpr And(SqlExpr? left, SqlExpr right) =>
        left is null ? right : new LogicalExpr(LogicalOperator.And, left, right);
}
