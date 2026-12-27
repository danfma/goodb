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
    IReadOnlyDictionary<LetClause, int> uses
)
{
    private bool _isOrdered;
    private bool _isReportedUnordered;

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
            stages.Close();
        }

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
            case OrderClause x:
                Order(x);
                break;
            case SkipClause x:
                stages.Current.Skip = Limit(x.Bound, "skip");
                break;
            case TakeClause x:
                stages.Current.Take = Limit(x.Bound, "take");
                break;
        }
    }

    private void Where(WhereClause clause)
    {
        scope.Joins = stages.Current.FilterJoins;

        stages.Current.Where.AddRange(
            WhereClauses.Translate([clause], scope, [.. context.Query.DeclaredParameters])
        );
    }

    private void Order(OrderClause clause)
    {
        _isOrdered = true;
        scope.Joins = stages.Current.OrderJoins;
        var translator = new PredicateTranslator(scope);

        foreach (var term in clause.Terms)
        {
            RefuseOptional(term.Key, "order by");

            if (translator.ReadWhole(term.Key) is not { } key)
            {
                continue;
            }

            if (!scope.ReadsAnyRow(term.Key) && !term.Key.ReadsCollection)
            {
                scope.Invalid(
                    term.Key.Location,
                    "'order by' takes a value of the row, not a fixed one"
                );
            }
            else if (key.Key is null && !key.Type.IsSortable)
            {
                context.Diagnostics.Add(
                    ValueComparison.Unsortable(
                        context.Query.Name,
                        term.Key.Location,
                        key.Member?.Name,
                        key.Type
                    )
                );
            }

            // A composite key orders by each of its columns, in the order of the key.
            stages.Current.OrderBy.AddRange(
                (key.Key?.Parts ?? [key]).Select(x => new SqlOrderExpr(
                    x.Sql,
                    term.Descending,
                    x.Type,
                    x.CanBeNull
                ))
            );
        }
    }

    private void Let(LetClause clause)
    {
        var count = uses.TryGetValue(clause, out var found) ? found : 0;
        var readsRow = scope.ReadsAnyRow(clause.Value);

        RefuseOptional(clause.Value, "let");

        if (clause.Value.Unwrapped is ItemExpression item && scope.IsEntityItem(item))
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
            if (count == 0)
            {
                Unused(() => scope.Collections!.Check(clause.Value));
            }

            return;
        }

        var bound = scope.BindCount;
        var joins = new List<SqlJoin>();
        scope.Joins = joins;
        var value = new PredicateTranslator(scope).ReadWhole(clause.Value);

        if (value is not null && count == 0)
        {
            scope.Forget(bound);
        }
        else if (value is not null)
        {
            stages.Current.Steps.AddRange(joins);
            value = Held(clause, value, count);
        }

        scope.Declare(
            clause.Name,
            new LetSymbol(value, null, readsRow) { Declaration = clause.Location }
        );
    }

    // The name of an item of entities is that of its row, which may not be there.
    private void LetItem(LetClause clause, ItemExpression item, int count, bool readsRow)
    {
        var bound = scope.BindCount;
        var joins = new List<SqlJoin>();
        scope.Joins = joins;

        if (scope.Collections?.ItemRow(item) is not { } row)
        {
            scope.Declare(
                clause.Name,
                new LetSymbol(null, null, readsRow) { Declaration = clause.Location }
            );

            return;
        }

        if (count == 0)
        {
            scope.Forget(bound);
        }
        else
        {
            stages.Current.Steps.AddRange(joins);
        }

        scope.Declare(row with { Name = clause.Name, Declaration = clause.Location });
    }

    // A value read once is written where it is read; one read twice is computed once.
    private Operand Held(LetClause clause, Operand value, int count)
    {
        // Another name of a value that is written where it is read would write it wherever that name is read.
        // A composite key is several values, which are written where they are read.
        var isWritten =
            value.Key is not null
            || clause.Value.Unwrapped is LiteralExpression or ParameterExpression
            || clause.Value.Unwrapped is NameExpression && (count < 2 || IsSingleTerm(value.Sql));

        if (isWritten)
        {
            return value;
        }

        if (count < 2)
        {
            return value with { Sql = new GroupExpr(value.Sql) };
        }

        var alias = context.ComputedAlias(clause.Name);
        scope.Computed(alias, value.Sql);

        stages.Current.Steps.Add(
            new ComputeJoin(alias, clause.Name, PredicateTranslator.Output(value))
            {
                After = [.. stages.Current.Where],
            }
        );

        return value with
        {
            Sql = new ColumnExpr(alias, clause.Name, StoredColumn.TypeOf(value.Sql, value.Type)),
            Member = null,
            Converted = value.CSharp,
            Input = null,
        };
    }

    private void Unused(System.Action check)
    {
        var bound = scope.BindCount;
        scope.Joins = [];
        check();
        scope.Forget(bound);
    }

    private void Join(JoinClause clause)
    {
        if (context.Entity(clause.Entity.Text, clause.Entity.Location) is not { } entity)
        {
            return;
        }

        var alias = context.Alias(clause.Alias, scope.Aliases);
        var row = new RowSymbol(clause.Alias, alias, entity) { Declaration = clause.Location };
        scope.Declare(row);
        RefuseOptional(clause.On, "join");

        var joins = new List<SqlJoin>();
        scope.Joins = joins;
        var errorsBefore = context.Errors;
        scope.Joining = alias;
        var on = new PredicateTranslator(scope).Condition(clause.On);
        scope.Joining = null;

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

        var guards = WhereClauses.CheckGuards(
            bound.When,
            bound.Parameter is null ? [] : [bound.Parameter],
            keyword + " " + written,
            scope,
            [.. context.Query.DeclaredParameters]
        );

        if (bound.Parameter is not { } parameter)
        {
            return new SqlLimit(false, 0, bound.Literal, guards);
        }

        var around = scope.Guards;
        scope.Guards = guards;
        var operand = scope.Parameter(parameter);
        scope.Guards = around;

        if (operand?.Sql is not ParamExpr bind || scope.RefusesMissing(operand, parameter.Location))
        {
            return null;
        }

        if (!operand.Type.IsInteger)
        {
            scope.Invalid(
                parameter.Location,
                $"'{keyword}' takes an integer, and '{parameter.Name}' is {operand.Type.Name}"
            );
        }
        // The generated method refuses a negative number before it runs, which only a number can be asked (045).
        else if (
            context.Query.Parameters.FirstOrDefault(x => x.Name == parameter.Name) is
            { CSharp: not null } converted
        )
        {
            context.Report(
                DiagnosticDescriptors.CSharpTypeAsRowCount,
                parameter.Location,
                keyword,
                converted.Name,
                converted.DslType
            );
        }

        if (context.NonNegative.All(x => x.Name != parameter.Name))
        {
            context.NonNegative.AddRange(
                context.Query.Parameters.Where(x => x.Name == parameter.Name)
            );
        }

        return new SqlLimit(true, bind.Index, 0, guards);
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

    // There is no 'when' on these clauses, so none can depend on a value that may be omitted.
    public void RefuseOptional(Expression expression, string clause)
    {
        foreach (var used in expression.DescendantsAndSelf().OfType<ParameterExpression>())
        {
            if (context.Query.DeclaredParameters.Any(x => x.Name == used.Name && x.IsOptional))
            {
                scope.Invalid(
                    used.Location,
                    $"'{used.Name}' is optional, and '{clause}' has no 'when' to leave it out"
                );
            }
        }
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
