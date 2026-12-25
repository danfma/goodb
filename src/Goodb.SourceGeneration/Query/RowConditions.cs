using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>
/// Each condition joined by <c>&amp;&amp;</c> at the top of a <c>where</c> reads a member of the row. A name alone is
/// never a member, so a forgotten alias would leave a condition that keeps or drops every row alike.
/// </summary>
internal static class RowConditions
{
    public static void Require(WhereClause clause, UnitScope scope)
    {
        foreach (var condition in Conjuncts(clause.Condition))
        {
            if (!ReadsMember(condition, scope.Unit.Alias))
            {
                scope.Report(
                    DiagnosticDescriptors.ConditionWithoutMember,
                    condition.Location,
                    scope.Unit.Name,
                    scope.Unit.Alias,
                    clause.ConditionText,
                    Suggestion(condition, scope.Unit)
                );
            }
        }
    }

    private static IEnumerable<Expression> Conjuncts(Expression expression) =>
        expression.Unwrapped is LogicalExpression { Operator: LogicalOperator.And } and
            ? Conjuncts(and.Left).Concat(Conjuncts(and.Right))
            : [expression.Unwrapped];

    private static bool ReadsMember(Expression condition, string alias) =>
        condition
            .DescendantsAndSelf()
            .OfType<NameExpression>()
            .Any(x => x.Segments.Count > 1 && x.Segments[0].Text == alias);

    // The condition with the alias where a name is also that of a member; otherwise the alias before the key.
    private static string Suggestion(Expression condition, UnitContext unit) =>
        condition switch
        {
            ComparisonExpression x when MemberNamed(x.Left, unit) is { } left =>
                $"{left} {x.Operator.Symbol()} {Written(x.Right)}",
            ComparisonExpression x when MemberNamed(x.Right, unit) is { } right =>
                $"{Written(x.Left)} {x.Operator.Symbol()} {right}",
            MembershipExpression { Parameter: { } list } x
                when MemberNamed(x.Operand, unit) is { } member =>
                $"{member} {(x.Negated ? "not in" : "in")} {list.Name}",
            _ => $"{unit.Alias}.{unit.Root.Key?.Name ?? unit.Root.Model.Properties[0].Name}",
        };

    private static string? MemberNamed(Expression expression, UnitContext unit) =>
        expression.Unwrapped is ParameterExpression x && unit.HasMember(x.Name)
            ? $"{unit.Alias}.{x.Name}"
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
