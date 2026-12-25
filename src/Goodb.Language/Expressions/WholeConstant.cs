using System;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A computation over whole literals alone, as C# computes it when it compiles.</summary>
internal static class WholeConstant
{
    private const decimal FarthestOfALong = 9223372036854775808m;

    /// <summary>Whether <paramref name="computation"/> is one, and stays in the type of its literals all the way.</summary>
    public static bool Is(Expression computation) => Value(computation) is not null;

    /// <summary>Whether it computes with whole literals alone, whatever it gives.</summary>
    public static bool IsOfWholeNumbers(Expression computation) =>
        computation
            .DescendantsAndSelf()
            .All(x =>
                x
                    is GroupedExpression
                        or NegationExpression
                        or PrefixExpression
                        or BitExpression
                        or ArithmeticExpression
                || x is LiteralExpression { Kind: LiteralKind.Number } literal
                    && LiteralTypes.NaturalType(literal.Text).IsInteger
            );

    /// <summary>
    /// The result of two whole numbers computed in <paramref name="type"/>, or null when it leaves that type. A
    /// division by zero is reported where it is translated, whatever stands for its value here.
    /// </summary>
    public static decimal? Computed(
        ArithmeticOperator operation,
        decimal left,
        decimal right,
        GoodbType type
    ) =>
        operation switch
        {
            ArithmeticOperator.Add => Within(left + right, type),
            ArithmeticOperator.Subtract => Within(left - right, type),
            ArithmeticOperator.Multiply => Product(left, right, type),
            _ when right == 0m => 0m,
            ArithmeticOperator.Divide => Within(decimal.Truncate(left / right), type),
            _ => Within(left % right, type),
        };

    /// <summary>The number with the other sign, or null when that leaves <paramref name="type"/>.</summary>
    public static decimal? Negated(decimal value, GoodbType type) => Within(-value, type);

    /// <summary><c>&amp;</c> or <c>|</c> of two whole numbers, which stays in the wider of their types.</summary>
    public static decimal Combined(BitOperator operation, decimal left, decimal right) =>
        operation == BitOperator.And ? (long)left & (long)right : (long)left | (long)right;

    /// <summary><c>~</c> of a whole number, which stays in its type.</summary>
    public static decimal Complemented(decimal value) => -value - 1;

    // The value of a computation over whole literals, or null when it is none or leaves its type on the way.
    private static (decimal Value, GoodbType Type)? Value(Expression expression)
    {
        switch (expression)
        {
            case LiteralExpression { Kind: LiteralKind.Number } x:
                var type = LiteralTypes.NaturalType(x.Text);

                return type.IsInteger
                    ? (decimal.Parse(x.Text, CultureInfo.InvariantCulture), type)
                    : null;
            case GroupedExpression x:
                return Value(x.Inner);
            case NegationExpression x:
                return Value(x.Operand) is { } negated
                    ? Typed(Negated(negated.Value, negated.Type), negated.Type)
                    : null;
            case PrefixExpression x:
                return Value(x.Operand) is { } prefixed
                    ? (
                        x.Operator == PrefixOperator.Complement
                            ? Complemented(prefixed.Value)
                            : prefixed.Value,
                        prefixed.Type
                    )
                    : null;
            case BitExpression x:
                return Value(x.Left) is { } first && Value(x.Right) is { } second
                    ? (
                        Combined(x.Operator, first.Value, second.Value),
                        Wider(first.Type, second.Type)
                    )
                    : null;
            case ArithmeticExpression x:
                if (Value(x.Left) is not { } left || Value(x.Right) is not { } right)
                {
                    return null;
                }

                var wider = Wider(left.Type, right.Type);

                return Typed(Computed(x.Operator, left.Value, right.Value, wider), wider);
            default:
                return null;
        }
    }

    // Two numbers of a Long can have a product that a decimal does not hold, so it is not computed to find out.
    private static decimal? Product(decimal left, decimal right, GoodbType type) =>
        right != 0m && Math.Abs(left) > FarthestOfALong / Math.Abs(right)
            ? null
            : Within(left * right, type);

    private static decimal? Within(decimal value, GoodbType type)
    {
        var fits =
            type == GoodbType.Long
                ? value >= long.MinValue && value <= long.MaxValue
                : value >= int.MinValue && value <= int.MaxValue;

        return fits ? value : null;
    }

    private static (decimal, GoodbType)? Typed(decimal? value, GoodbType type) =>
        value is { } held ? (held, type) : null;

    private static GoodbType Wider(GoodbType left, GoodbType right) =>
        left == GoodbType.Long ? left : right;
}
