using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// The parentheses of an expression that is compared with another one (106): each operand that is computed has them, and
/// nothing else, so that two that differ in the ones that were written are the same.
/// </summary>
internal static class ExpressionGroups
{
    /// <summary>The same expression, with its own parentheses in place of those that were written.</summary>
    public static Expression Canonical(Expression expression)
    {
        var bare = Bare(expression);

        // The arguments of a call and the items of a list are apart by themselves.
        return bare switch
        {
            FunctionExpression => bare.WithChildren(Canonical),
            MembershipExpression membership => membership with
            {
                Operand = Operand(membership.Operand),
            },
            _ => bare.WithChildren(Operand),
        };
    }

    private static Expression Operand(Expression expression)
    {
        var operand = Canonical(expression);

        return IsComputed(operand) ? new GroupedExpression(operand, operand.Location) : operand;
    }

    private static Expression Bare(Expression expression) =>
        expression is GroupedExpression group ? Bare(group.Inner) : expression;

    private static bool IsComputed(Expression expression) =>
        expression
            is not (
                NameExpression
                or LiteralExpression
                or NullExpression
                or FunctionExpression
                or PropertyExpression
                or NegationExpression { Operand: LiteralExpression }
            );
}
