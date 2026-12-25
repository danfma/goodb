using System;
using System.Globalization;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A computation over whole literals alone, as C# computes it when it compiles.</summary>
internal static class WholeConstant
{
    private const decimal FarthestOfALong = 9223372036854775808m;

    /// <summary>Whether <paramref name="computation"/> is one, and stays in the type of its literals all the way.</summary>
    public static bool Is(Expression computation) => Value(computation) is not null;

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
                    ? Within(-negated.Value, negated.Type)
                    : null;
            case PrefixExpression x:
                return Value(x.Operand) is { } prefixed
                    ? Within(
                        x.Operator == PrefixOperator.Complement
                            ? -prefixed.Value - 1
                            : prefixed.Value,
                        prefixed.Type
                    )
                    : null;
            case BitExpression x:
                return Value(x.Left) is { } first && Value(x.Right) is { } second
                    ? Within(
                        x.Operator == BitOperator.And
                            ? (long)first.Value & (long)second.Value
                            : (long)first.Value | (long)second.Value,
                        Wider(first.Type, second.Type)
                    )
                    : null;
            case ArithmeticExpression x:
                return Value(x.Left) is { } left && Value(x.Right) is { } right
                    ? Computed(x.Operator, left.Value, right.Value, Wider(left.Type, right.Type))
                    : null;
            default:
                return null;
        }
    }

    // A division by zero is reported where it is translated, whatever stands for its value here.
    private static (decimal, GoodbType)? Computed(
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
            _ when right == 0m => Within(0m, type),
            ArithmeticOperator.Divide => Within(decimal.Truncate(left / right), type),
            _ => Within(left % right, type),
        };

    // Two numbers of a Long can have a product that a decimal does not hold, so it is not computed to find out.
    private static (decimal, GoodbType)? Product(decimal left, decimal right, GoodbType type) =>
        right != 0m && Math.Abs(left) > FarthestOfALong / Math.Abs(right)
            ? null
            : Within(left * right, type);

    private static (decimal, GoodbType)? Within(decimal value, GoodbType type)
    {
        var fits =
            type == GoodbType.Long
                ? value >= long.MinValue && value <= long.MaxValue
                : value >= int.MinValue && value <= int.MaxValue;

        return fits ? (value, type) : null;
    }

    private static GoodbType Wider(GoodbType left, GoodbType right) =>
        left == GoodbType.Long ? left : right;
}
