using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>Translates the clauses of one block, in the order they are read, into its stages (026).</summary>
internal sealed class ClausePlanner(
    UnitScope scope,
    PlanningContext context,
    QueryStages stages,
    IReadOnlyDictionary<LetClause, LetUse> uses
)
{
    private readonly GroupPlanner _groups = new(scope, context);
    private bool _isOrdered = stages.HasOrder;
    private bool _isReportedUnordered;

    /// <summary>The row of a query in parentheses, which its conditions are about; null for that of the unit.</summary>
    public RowSymbol? Row { get; init; }

    /// <summary>The names visible outside this query block, which survive <c>group … into g</c> (087).</summary>
    public required VisibleNames OuterNames { get; init; }

    /// <summary>The SQL alias of the root table of this block, used when sealing a paged grouped stage (087).</summary>
    public required string RootAlias { get; init; }

    /// <summary>What the rows of the source are of; null for a query without rows.</summary>
    public required CatalogEntity? Source { get; init; }

    public void Read(IEnumerable<QueryClause> clauses)
    {
        foreach (var clause in clauses)
        {
            Read(clause);
        }
    }

    private void Read(QueryClause clause)
    {
        // What follows a page applies to that page.
        if (stages.Current.IsPaged && clause is not (SkipClause or TakeClause))
        {
            if (stages.Current.IsGrouped)
            {
                _groups.SealStage(stages.Current, RootAlias, OuterNames);
            }

            stages.Close();
        }

        // The keys of a 'group' and of a 'pick' are written again elsewhere, and an 'on' is read before its row is there.
        var computed = scope.Computed;

        if (clause is JoinClause or GroupClause or PickClause)
        {
            scope.Computed = null;
        }

        ReadIntoStage(clause);
        scope.Computed = computed;
    }

    private void ReadIntoStage(QueryClause clause)
    {
        switch (clause)
        {
            case WhereClause x:
                Where(x);
                break;
            case LetClause x:
                Let(x);
                break;
            case JoinClause x:
                Join(x);
                break;
            case GroupClause x:
                Group(x);
                break;
            case OrderClause x:
                Order(x);
                break;
            case SkipClause x:
                stages.Current.Skip = Limit(x.Bound, "skip");
                break;
            case TakeClause x:
                stages.Current.Take = Limit(x.Bound, "take");
                break;
            case PickClause x:
                Pick(x);
                break;
        }
    }

    // The rows of each key are numbered in a block of their own, and what follows applies to those it keeps (094).
    private void Pick(PickClause clause)
    {
        if (!_isOrdered)
        {
            scope.Report(
                DiagnosticDescriptors.UnorderedPick,
                clause.Bound.Location,
                context.Query.Name
            );
        }

        // The groups are made first, so that their aggregates are columns of the rows that are numbered.
        if (stages.Current.IsGrouped)
        {
            _groups.SealStage(stages.Current, RootAlias, OuterNames);
            stages.Close();
        }

        scope.Joins = stages.Current.FilterJoins;
        var keys = clause.Keys.SelectMany(PickKey).ToList();

        if (PickCount(clause.Bound) is { } count)
        {
            stages.Pick(keys, count, RootAlias);
        }
    }

    // A reference is each part of its key, and none of them has a value where there is no reference.
    private IEnumerable<SqlGroupExpr> PickKey(Expression key)
    {
        var operands = new KeyOperands(scope, DiagnosticDescriptors.InvalidPick);

        if (
            !operands.IsValid(
                key,
                key.Location,
                subject: "a key of 'pick'",
                wholeRowAdvice: _ => "name a member of it"
            ) || new PredicateTranslator(scope).ReadWhole(key) is not { } value
        )
        {
            return [];
        }

        if (!scope.ReadsAnyRow(key))
        {
            InvalidPick(key.Location, "a key of 'pick' is a value of the row, not a fixed one");
        }
        else if (value.Key is null && !value.Type.CanGroup)
        {
            InvalidPick(
                key.Location,
                $"a key of 'pick' has type {value.TypeName}, whose values cannot be compared"
            );
        }

        // A computed Decimal is told apart by the digits that C# holds, as it is in a 'group'.
        return (value.Key?.Parts ?? [value]).Select(x => new SqlGroupExpr(
            PredicateTranslator.Output(x),
            x.Type
        ));
    }

    private SqlLimit? PickCount(PageBound bound)
    {
        if (
            bound.Parameter is { } named
            && context.Query.DeclaredParameters.Any(x => x.Name == named.Name && x.MayBeMissing)
        )
        {
            InvalidPick(
                named.Location,
                $"'pick' always applies, and '{named.Name}' may be missing; declare it without '?'"
            );

            return null;
        }

        return RowSelectionClauses.TranslateBound(
            bound,
            "pick",
            scope,
            [.. context.Query.Parameters],
            guards: [],
            context.NonNegative,
            context.Diagnostics
        );
    }

    private void InvalidPick(LocationInfo location, string message) =>
        scope.Report(DiagnosticDescriptors.InvalidPick, location, message);

    private void Group(GroupClause clause) => _groups.Plan(clause, stages, OuterNames, RootAlias);

    private void Where(WhereClause clause)
    {
        scope.Joins = stages.Current.FilterJoins;

        var translated = WhereClauses.Translate(
            [clause],
            scope,
            [.. context.Query.DeclaredParameters],
            stages.Current.IsGrouped ? null : Row
        );

        if (
            stages.Current.IsGrouped
            && stages.Current.GroupAlias is { } groupAlias
            && translated.Any(x => SqlInspect.HasSubqueryReadingGroupAggregate(x, groupAlias))
        )
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                clause.Condition.Location,
                $"cannot reference an aggregate over group '{groupAlias}' inside a subquery in 'where'"
            );

            return;
        }

        var target = stages.Current.IsGrouped ? stages.Current.Having : stages.Current.Where;
        target.AddRange(translated);
    }

    private void Order(OrderClause clause)
    {
        _isOrdered = true;
        scope.Joins = stages.Current.OrderJoins;

        var translated = RowSelectionClauses.TranslateOrderBy(
            context.Query.Name,
            clause.Terms,
            scope,
            context.Diagnostics
        );

        if (
            stages.Current.IsGrouped
            && stages.Current.GroupAlias is { } groupAlias
            && clause.Terms.Count > 0
            && translated.Any(x => SqlInspect.HasSubqueryReadingGroupAggregate(x.Expr, groupAlias))
        )
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedGroupQueryClause,
                clause.Terms[0].Key.Location,
                $"cannot reference an aggregate over group '{groupAlias}' inside a subquery in 'order by'"
            );

            return;
        }

        stages.Current.OrderBy.AddRange(translated);
    }

    private void Let(LetClause clause)
    {
        var (count, isNamed) = uses.TryGetValue(clause, out var found) ? found : default;
        var readsRow = scope.ReadsAnyRow(clause.Value);

        if (
            (
                clause.Value.Unwrapped is NameExpression { Segments.Count: 1 } groupName
                && scope.Group(groupName.Segments[0].Text) is not null
            ) || clause.Value.Unwrapped is SubqueryExpression { Query.IsGroupSource: true }
        )
        {
            var groupText = clause.Value.Unwrapped is SubqueryExpression subquery
                ? subquery.Query.SourceSegments[0].Text
                : ((NameExpression)clause.Value.Unwrapped).Segments[0].Text;

            scope.Report(
                DiagnosticDescriptors.InvalidGroupScopeUse,
                clause.Value.Location,
                $"group '{groupText}' can only be queried inside an aggregate function, not bound as a collection"
            );

            scope.Declare(
                clause.Name,
                new LetSymbol(null, null, readsRow) { Declaration = clause.Location }
            );

            return;
        }

        if (
            clause.Value.Unwrapped is ItemExpression item
            && scope.IsEntityItem(item)
            && !scope.IsOfATable(item)
        )
        {
            LetItem(clause, item, count, readsRow);

            return;
        }

        if (scope.IsCollection(clause.Value))
        {
            var named = new LetSymbol(null, clause.Value, readsRow)
            {
                Among = scope.Capture(),
                Declaration = clause.Location,
            };
            scope.Declare(clause.Name, named);

            // It is checked where it is used, so one that is never used is checked here.
            if (!isNamed)
            {
                scope.ReadApart(() => scope.Collections!.Check(clause.Value));
            }

            return;
        }

        var value = count == 0 ? ReadUnjoined(() => LetValue(clause)) : ReadJoined(clause);

        if (value is not null && isNamed && stages.Current.IsGrouped)
        {
            RefuseRepeated(clause, value);
        }

        // One that nothing reads keeps no value, so that sealing a grouped stage never writes it.
        scope.Declare(
            clause.Name,
            new LetSymbol(
                count == 0 || value is null ? null : Held(clause, value, count),
                null,
                readsRow
            )
            {
                Declaration = clause.Location,
                Type = value?.TypeDescription,
                // What only unused ones read is not looked into.
                Checked = value is not null && isNamed ? Checked(clause, value) : null,
            }
        );
    }

    private Operand? LetValue(LetClause clause) =>
        new PredicateTranslator(scope).ReadWhole(clause.Value);

    private Operand? ReadJoined(LetClause clause)
    {
        var joins = new List<SqlJoin>();
        scope.Joins = joins;

        if (LetValue(clause) is not { } value)
        {
            return null;
        }

        stages.Current.Steps.AddRange(joins);

        return value;
    }

    // Read by nothing in the statement, it joins nothing: the stage only remembers which rows it would have.
    private T ReadUnjoined<T>(System.Func<T> read) =>
        scope.ReadApart(() =>
        {
            var value = read();
            stages.Current.Unjoined.UnionWith(scope.Joins.Select(x => x.Target.Alias!));

            return value;
        });

    // The name of an item of entities is that of its row, which may not be there.
    private void LetItem(LetClause clause, ItemExpression item, int count, bool readsRow)
    {
        var joins = new List<SqlJoin>();

        if (ItemRow(item, count, joins) is not { } row)
        {
            scope.Declare(
                clause.Name,
                new LetSymbol(null, null, readsRow) { Declaration = clause.Location }
            );

            return;
        }

        stages.Current.Steps.AddRange(joins);
        scope.Declare(row with { Name = clause.Name, Declaration = clause.Location });
    }

    private RowSymbol? ItemRow(ItemExpression item, int count, List<SqlJoin> joins)
    {
        if (count == 0)
        {
            return ReadUnjoined(() => scope.Collections?.ItemRow(item));
        }

        scope.Joins = joins;

        return scope.Collections?.ItemRow(item);
    }

    // The groups of a query are made after all that is computed once for a row, so nothing says of which row around they
    // are.
    private void RefuseRepeated(LetClause clause, Operand value)
    {
        if (Computed.IsRepeatedAround(value))
        {
            scope.Report(
                DiagnosticDescriptors.ArgumentNotHeld,
                clause.Value.Location,
                context.Query.Name,
                clause.Name,
                "for each row of the query around, after a 'group'"
            );
        }
    }

    // A value read once is written where it is read, unless that is once for several rows of a query around; one read
    // twice is computed once.
    private Operand Held(LetClause clause, Operand value, int count)
    {
        if (IsWritten(clause, value, count))
        {
            return value;
        }

        // Aggregates cannot appear in a FROM LATERAL join; inline post-group lets in the grouped SELECT block.
        if (stages.Current.IsGrouped || count < 2 && !Computed.IsRepeatedAround(value))
        {
            return value with { Sql = new GroupExpr(value.Sql) };
        }

        return Computed.Add(clause.Name, value);
    }

    // What is only checked is held to what a body that reads it twice is held to, whatever the statement reads.
    private CheckedValue Checked(LetClause clause, Operand value) =>
        IsWritten(clause, value, count: 2)
            ? new CheckedValue(value, value, GroupedIn: null)
            : new CheckedValue(
                value with
                {
                    Sql = new GroupExpr(value.Sql),
                },
                Computed.StandIn(clause.Name, value),
                stages.Current.IsGrouped ? stages.Current : null
            );

    // Another name of a value that is written where it is read would write it wherever that name is read.
    // A composite key is several values, which are written where they are read.
    private static bool IsWritten(LetClause clause, Operand value, int count) =>
        value.Key is not null
        || clause.Value.Unwrapped is LiteralExpression or ParameterExpression
        || clause.Value.Unwrapped is NameExpression && (count < 2 || IsSingleTerm(value.Sql));

    private ComputedValues Computed => new(scope, context, stages, RowAlias, Source);

    private string? RowAlias => Source is null ? null : RootAlias;

    private void Join(JoinClause clause)
    {
        if (context.Entity(clause.Entity.Text, clause.Entity.Location) is not { } entity)
        {
            return;
        }

        var alias = context.Alias(clause.Alias, scope.Aliases);
        var row = new RowSymbol(clause.Alias, alias, entity) { Declaration = clause.Location };
        scope.Declare(row);

        var joins = new List<SqlJoin>();
        scope.Joins = joins;
        var errorsBefore = context.Errors;

        // A query in the condition is computed for each pair of rows.
        stages.Current.JoinedKeys.AddRange(RowKey.Of(entity, alias, context));
        var on = new PredicateTranslator(scope).Condition(clause.On);

        // Later clauses and the result may find no row.
        scope.Declare(row with { IsOptional = clause.IsLeft });

        if (on is null || context.Errors > errorsBefore)
        {
            return;
        }

        CheckCondition(clause);

        // The reference of the joined row would have to be joined before the row is.
        if (joins.Any(x => SqlRewriter.Reads(x.On).Contains(alias)))
        {
            scope.Report(
                DiagnosticDescriptors.UnsupportedForm,
                clause.On.Location,
                $"'on' does not follow a reference of '{clause.Alias}'; compare a member of it"
            );

            return;
        }

        var table = EntityTables.Of(entity.Model, entity.DefaultSchema, context.Convention);

        stages.Current.Steps.AddRange(joins);
        stages.Current.MayRepeatRows = true;

        stages.Current.Steps.Add(
            new SqlJoin(
                new TableSource(table, alias),
                clause.IsLeft ? JoinKind.Left : JoinKind.Inner,
                on
            )
        );
    }

    private void CheckCondition(JoinClause clause)
    {
        var readsJoined = clause
            .On.DescendantsAndSelf()
            .OfType<NameExpression>()
            .Any(x => x.ReadsMemberOf(clause.Alias));

        if (!readsJoined)
        {
            scope.Report(
                DiagnosticDescriptors.ConditionWithoutMember,
                clause.On.Location,
                context.Query.Name,
                clause.Alias,
                clause.OnText,
                $"{clause.Alias}.id == …"
            );
        }
    }

    private SqlLimit? Limit(PageBound bound, string keyword)
    {
        CheckOrderOfPage(bound);

        var written = bound.Parameter is { } named
            ? named.Name
            : bound.Literal.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var declared = context.Query.DeclaredParameters.ToList();
        var guards = WhereClauses.CheckGuards(bound.When, scope, declared);

        var used = new[] { bound.Parameter }.OfType<ParameterExpression>().ToList();
        var clause = new OmissibleClause(keyword + " " + written, guards, used, used);

        return WhereClauses.Read(
            clause,
            bound.When,
            scope,
            declared,
            () =>
                RowSelectionClauses.TranslateBound(
                    bound,
                    keyword,
                    scope,
                    [.. context.Query.Parameters],
                    guards,
                    context.NonNegative,
                    context.Diagnostics
                )
        );
    }

    private void CheckOrderOfPage(PageBound bound)
    {
        if (_isOrdered || _isReportedUnordered)
        {
            return;
        }

        _isReportedUnordered = true;

        context.Diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.UnorderedPage,
                bound.Location,
                new EquatableArray<string>([context.Query.Name])
            )
        );
    }

    // A column, a parameter or a constant, or the length of one, in however many parentheses.
    private static bool IsSingleTerm(SqlExpr sql) =>
        sql switch
        {
            GroupExpr group => IsSingleTerm(group.Inner),
            TextFunctionExpr { Function: TextFunction.Length or TextFunction.ByteLength } length =>
                IsSingleTerm(length.Text),
            _ => sql is ColumnExpr or ParamExpr or LiteralExpr,
        };
}
