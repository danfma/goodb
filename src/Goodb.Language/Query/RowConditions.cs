using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Each condition joined by <c>&amp;&amp;</c> at the top of a <c>where</c> reads a member of the row. A name alone is
/// never a member, so a forgotten alias would leave a condition that keeps or drops every row alike. One that shows a
/// parameter to be there for a condition after it (#423) is part of that one, and needs no member of its own.
/// Neither does one that shows it to the <c>set</c> of an <c>update</c> (#472), beside one that chooses the rows.
/// </summary>
internal static class RowConditions
{
    /// <param name="clause">The clause.</param>
    /// <param name="scope">What the names of its condition mean.</param>
    /// <param name="row">The row that it is about, where that is not the one of the unit.</param>
    /// <param name="readBySet">The parameters that the <c>set</c> reads as shown by the clause.</param>
    public static void Require(
        WhereClause clause,
        UnitScope scope,
        RowSymbol? row = null,
        ImmutableHashSet<string>? readBySet = null
    )
    {
        var about = row ?? new RowSymbol(scope.Unit.Alias, scope.Unit.Alias, scope.Unit.Root);

        var conditions = Required(clause.Condition).ToList();

        var choosesRows = conditions.Any(scope.ReadsAnyRow);

        bool IsForTheSet(Expression condition) =>
            choosesRows
            && readBySet is not null
            && condition is NullTestExpression { Negated: true, Operand: ParameterExpression asked }
            && readBySet.Contains(asked.Name);

        for (var i = 0; i < conditions.Count; i++)
        {
            var condition = conditions[i];

            if (
                !scope.ReadsAnyRow(condition)
                && !IsAskedFor(condition, conditions.Skip(i + 1))
                && !IsForTheSet(condition)
            )
            {
                scope.Report(
                    DiagnosticDescriptors.ConditionWithoutMember,
                    condition.Location,
                    scope.Unit.Name,
                    about.Name,
                    clause.ConditionText,
                    Suggestion(condition, about)
                );
            }
        }
    }

    private static bool IsAskedFor(Expression condition, IEnumerable<Expression> after)
    {
        var shown = ShownPresence.Where(condition);

        return shown.Count > 0
            && after
                .SelectMany(x => x.DescendantsAndSelf())
                .Any(x => x is ParameterExpression parameter && shown.Contains(parameter.Name));
    }

    // Parentheses around conditions joined by '&&' do not make one condition of them.
    private static IEnumerable<Expression> Required(Expression condition) =>
        condition.Unwrapped.Conjuncts().SelectMany(x => x is GroupedExpression ? Required(x) : [x]);

    // The condition with the alias where a name is also that of a member; otherwise the alias before the key.
    private static string Suggestion(Expression condition, RowSymbol row) =>
        condition switch
        {
            ComparisonExpression x when MemberNamed(x.Left, row) is { } left =>
                $"{left} {x.Operator.Symbol()} {Written(x.Right)}",
            ComparisonExpression x when MemberNamed(x.Right, row) is { } right =>
                $"{Written(x.Left)} {x.Operator.Symbol()} {right}",
            MembershipExpression { Parameter: { } list } x
                when MemberNamed(x.Operand, row) is { } member =>
                $"{member} {(x.Negated ? "not in" : "in")} {list.Name}",
            _ =>
                $"{row.Name}.{row.Entity.Key?.Name
                ?? (row.Entity.Model.Properties.Count > 0 ? row.Entity.Model.Properties[0].Name : "id")} == …",
        };

    private static string? MemberNamed(Expression expression, RowSymbol row) =>
        expression.Unwrapped is ParameterExpression x && row.Entity.HasMember(x.Name)
            ? $"{row.Name}.{x.Name}"
            : null;

    private static string Written(Expression expression) =>
        expression.Unwrapped switch
        {
            ParameterExpression x => x.Name,
            NameExpression x => x.Path,
            LiteralExpression { Kind: LiteralKind.Text } x => $"\"{x.Text}\"",
            LiteralExpression x => x.Text,
            _ => "…",
        };
}
