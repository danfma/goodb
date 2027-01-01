using System.Collections.Generic;
using System.Collections.Immutable;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// The parameters that a condition has shown to be there (#423), where a part of an expression is read: the one place that
/// knows it, for what judges a clause as written and for the scope that every reader of a parameter asks.
/// </summary>
/// <remarks>
/// What holds is that the condition is true, and what does not is that it is false or missing. <c>is null</c> is never missing,
/// so it shows the same in both.
/// </remarks>
internal static class ShownPresence
{
    private static readonly ImmutableHashSet<string> Nothing = ImmutableHashSet.Create<string>(
        System.StringComparer.Ordinal
    );

    /// <summary>What <paramref name="whole"/> shows to <paramref name="part"/>, which is one of its children.</summary>
    public static ImmutableHashSet<string> To(Expression part, Expression whole) =>
        whole switch
        {
            LogicalExpression x when ReferenceEquals(part, x.Right) => By(
                x.Left,
                holds: x.Operator == LogicalOperator.And
            ),
            ChoiceExpression x when ReferenceEquals(part, x.Then) => By(x.Condition, holds: true),
            ChoiceExpression x when ReferenceEquals(part, x.Otherwise) => By(
                x.Condition,
                holds: false
            ),
            _ => Nothing,
        };

    /// <summary>What <paramref name="condition"/> shows to what is read only where it holds.</summary>
    public static ImmutableHashSet<string> Where(Expression condition) =>
        By(condition, holds: true);

    /// <summary>
    /// The conditions joined by <c>&amp;&amp;</c> in <paramref name="condition"/>, for what reads them one by one, each with what
    /// those before it show.
    /// </summary>
    public static IEnumerable<(Expression Condition, ImmutableHashSet<string> Shown)> Conjuncts(
        Expression condition
    )
    {
        var shown = Nothing;

        foreach (var conjunct in condition.Conjuncts())
        {
            yield return (conjunct, shown);
            shown = shown.Union(Where(conjunct));
        }
    }

    private static ImmutableHashSet<string> By(Expression condition, bool holds) =>
        condition switch
        {
            GroupedExpression x => By(x.Inner, holds),
            NotExpression x => By(x.Operand, !holds),
            NullTestExpression { Operand: ParameterExpression parameter } x
                when x.Negated == holds => Nothing.Add(parameter.Name),
            LogicalExpression x => ByBoth(x, holds),
            _ => Nothing,
        };

    // An '&&' that holds, and an '||' that does not, say so of each side. Otherwise one of the two does, and not which.
    private static ImmutableHashSet<string> ByBoth(LogicalExpression logical, bool holds)
    {
        var left = By(logical.Left, holds);
        var right = By(logical.Right, holds);

        return logical.Operator == LogicalOperator.And == holds
            ? left.Union(right)
            : left.Intersect(right);
    }
}
