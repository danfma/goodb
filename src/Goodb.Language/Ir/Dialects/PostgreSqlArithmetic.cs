using System;
using System.Globalization;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// Says which type a check has to write for an operation that PostgreSQL would otherwise compute in another one than
/// C#: <c>smallint</c> or <c>integer</c> where the result can leave it, and an exact <c>numeric</c> for a
/// <c>Double</c>. A definition holds its literals as written, so nothing else gives them a type.
/// </summary>
internal static class PostgreSqlArithmetic
{
    // Between 0001-01-02 and 9999-12-30, as a difference with a day outside them fails.
    private static readonly Range DaysOfTheCalendar = new(-3652056, 3652056);

    /// <summary>The type to write for an operand, or <see langword="null"/> where the text needs none.</summary>
    public static GoodbType? StatedType(ArithmeticExpr arithmetic)
    {
        var (natural, range) = Natural(arithmetic);

        return Stated(natural, range, arithmetic.Type);
    }

    /// <inheritdoc cref="StatedType(ArithmeticExpr)"/>
    // The sign of a number is the same before and after it is converted, so only a whole number needs a word.
    public static GoodbType? StatedType(NegateExpr negation)
    {
        var (natural, range) = Natural(negation);

        return negation.Type.IsInteger ? Stated(natural, range, negation.Type) : null;
    }

    private static GoodbType? Stated(PostgreSqlNumber natural, Range range, GoodbType type)
    {
        if (type == GoodbType.Double)
        {
            return natural == PostgreSqlNumber.DoublePrecision ? null : type;
        }

        var isTooNarrow = type.IsInteger && natural < NumberOf(type) && !Holds(natural, range);

        return isTooNarrow ? type : null;
    }

    private static (PostgreSqlNumber Natural, Range Range) Natural(ArithmeticExpr arithmetic)
    {
        var left = Computed(arithmetic.Left);
        var right = Computed(arithmetic.Right);

        return (
            Combined(left.Number, right.Number),
            Result(arithmetic.Operator, left.Range, right.Range)
        );
    }

    // PostgreSQL reads a sign with the number after it, in parentheses or not: -(2147483648) is an integer.
    private static (PostgreSqlNumber Natural, Range Range) Natural(NegateExpr negation)
    {
        if (Unwrapped(negation.Operand) is LiteralExpr literal && literal.Text[0] != '-')
        {
            return OfLiteral("-" + literal.Text);
        }

        var operand = Computed(negation.Operand);

        return (operand.Number, new Range(-operand.Range.High, -operand.Range.Low));
    }

    // What PostgreSQL computes an operand as, once the types that the check writes are written, and the values it
    // can have.
    private static (PostgreSqlNumber Number, Range Range) Computed(SqlExpr expression)
    {
        switch (expression)
        {
            case ColumnExpr x:
                return OfColumn(x.Type);
            case LiteralExpr x:
                return OfLiteral(x.Text);
            // Written with the cast to its type, so it is a number of that type, as a column is.
            case SessionExpr x:
                return OfColumn(x.Type);
            case GroupExpr x:
                return Computed(x.Inner);
            case CastExpr x:
                return Computed(x.Operand);
            case ComplementExpr x:
                var complemented = Computed(x.Operand);
                var range = complemented.Range;

                return (complemented.Number, new Range(-range.High - 1, -range.Low - 1));
            case BitExpr x:
                return OfBits(x.Operator, Computed(x.Left), Computed(x.Right));
            case ArithmeticExpr { IsOfDays: true }:
                return (PostgreSqlNumber.Integer, DaysOfTheCalendar);
            case ArithmeticExpr x:
                return After(Natural(x), x.Type);
            case CoalesceExpr x:
                return OfEither(Computed(x.Value), Computed(x.Fallback));
            case NegateExpr x:
                var negated = Natural(x);

                return x.Type.IsInteger ? After(negated, x.Type) : negated;
            default:
                throw new NotSupportedException(
                    $"A check cannot compute with {expression.GetType().Name}."
                );
        }
    }

    // PostgreSQL refuses a result outside of the type it computes in, so no value is there.
    private static (PostgreSqlNumber, Range) After(
        (PostgreSqlNumber Natural, Range Range) computed,
        GoodbType type
    )
    {
        var number = Stated(computed.Natural, computed.Range, type) is { } stated
            ? NumberOf(stated)
            : computed.Natural;

        return (number, computed.Range.Within(Whole(number)));
    }

    // COALESCE is taken to be computed in the wider type of the two, and has a value of either of them.
    private static (PostgreSqlNumber, Range) OfEither(
        (PostgreSqlNumber Number, Range Range) value,
        (PostgreSqlNumber Number, Range Range) fallback
    )
    {
        var range = new Range(
            Math.Min(value.Range.Low, fallback.Range.Low),
            Math.Max(value.Range.High, fallback.Range.High)
        );

        return (Combined(value.Number, fallback.Number), range);
    }

    private static SqlExpr Unwrapped(SqlExpr expression) =>
        expression is GroupExpr group ? Unwrapped(group.Inner) : expression;

    private static (PostgreSqlNumber, Range) OfColumn(GoodbType type)
    {
        var range = type.Name switch
        {
            "Byte" => new Range(byte.MinValue, byte.MaxValue),
            "Short" => new Range(short.MinValue, short.MaxValue),
            "Int" => new Range(int.MinValue, int.MaxValue),
            "Long" => new Range(long.MinValue, long.MaxValue),
            _ => default,
        };

        return (NumberOf(type), range);
    }

    // PostgreSQL reads a whole literal as an integer or a bigint, whichever holds it, and any other as numeric.
    private static (PostgreSqlNumber, Range) OfLiteral(string text)
    {
        if (
            !long.TryParse(
                text,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var value
            )
        )
        {
            return (PostgreSqlNumber.Numeric, default);
        }

        var number = value is >= int.MinValue and <= int.MaxValue
            ? PostgreSqlNumber.Integer
            : PostgreSqlNumber.Bigint;

        return (number, new Range(value, value));
    }

    private static (PostgreSqlNumber, Range) OfBits(
        BitOperator operation,
        (PostgreSqlNumber Number, Range Range) left,
        (PostgreSqlNumber Number, Range Range) right
    )
    {
        var number = Combined(left.Number, right.Number);

        var range =
            operation == BitOperator.And
                ? CommonBits(number, left.Range, right.Range)
                : EitherBits(number, left.Range, right.Range);

        return (number, range);
    }

    // A side that is not negative clears the sign, and '&' is no larger than it.
    private static Range CommonBits(PostgreSqlNumber number, Range left, Range right) =>
        (left.Low < 0, right.Low < 0) switch
        {
            (true, true) => Whole(number),
            (true, false) => new Range(0, right.High),
            (false, true) => new Range(0, left.High),
            _ => new Range(0, Math.Min(left.High, right.High)),
        };

    // Of two numbers that are not negative, '|' has no higher bit than both.
    private static Range EitherBits(PostgreSqlNumber number, Range left, Range right)
    {
        if (left.Low < 0 || right.Low < 0)
        {
            return Whole(number);
        }

        var next = 1d;

        while (next <= Math.Max(left.High, right.High))
        {
            next *= 2;
        }

        return new Range(0, next - 1);
    }

    private static Range Whole(PostgreSqlNumber number) =>
        number switch
        {
            PostgreSqlNumber.Smallint => new Range(short.MinValue, short.MaxValue),
            PostgreSqlNumber.Integer => new Range(int.MinValue, int.MaxValue),
            _ => new Range(long.MinValue, long.MaxValue),
        };

    private static Range Result(ArithmeticOperator operation, Range left, Range right)
    {
        switch (operation)
        {
            case ArithmeticOperator.Add:
                return new Range(left.Low + right.Low, left.High + right.High);
            case ArithmeticOperator.Subtract:
                return new Range(left.Low - right.High, left.High - right.Low);
            case ArithmeticOperator.Multiply:
                var low = Math.Min(
                    Math.Min(left.Low * right.Low, left.Low * right.High),
                    Math.Min(left.High * right.Low, left.High * right.High)
                );

                var high = Math.Max(
                    Math.Max(left.Low * right.Low, left.Low * right.High),
                    Math.Max(left.High * right.Low, left.High * right.High)
                );

                return new Range(low, high);
            case ArithmeticOperator.Divide:
                // No quotient is larger than its dividend, and two numbers that are not negative give none below zero.
                var quotient = left.Magnitude;
                var isNegative = left.Low < 0 || right.Low < 0;

                return new Range(isNegative ? -quotient : 0, quotient);
            default:
                var rest = Math.Min(left.Magnitude, Math.Max(right.Magnitude - 1, 0));

                return new Range(left.Low < 0 ? -rest : 0, rest);
        }
    }

    private static PostgreSqlNumber Combined(PostgreSqlNumber left, PostgreSqlNumber right)
    {
        var wider = left > right ? left : right;

        // A real with anything else is computed in double precision.
        return wider == PostgreSqlNumber.Real && left != right
            ? PostgreSqlNumber.DoublePrecision
            : wider;
    }

    private static bool Holds(PostgreSqlNumber number, Range range) =>
        number switch
        {
            PostgreSqlNumber.Smallint => range.Low >= short.MinValue
                && range.High <= short.MaxValue,
            PostgreSqlNumber.Integer => range.Low >= int.MinValue && range.High <= int.MaxValue,
            _ => true,
        };

    private static PostgreSqlNumber NumberOf(GoodbType type) =>
        type.Name switch
        {
            "Byte" or "Short" => PostgreSqlNumber.Smallint,
            "Int" => PostgreSqlNumber.Integer,
            "Long" => PostgreSqlNumber.Bigint,
            "Float" => PostgreSqlNumber.Real,
            "Double" => PostgreSqlNumber.DoublePrecision,
            _ => PostgreSqlNumber.Numeric,
        };

    // The values a whole number can have. A double is exact enough to tell them from the limits of a narrower type.
    private readonly record struct Range(double Low, double High)
    {
        public double Magnitude => Math.Max(Math.Abs(Low), Math.Abs(High));

        public Range Within(Range limits) =>
            new(Math.Max(Low, limits.Low), Math.Min(High, limits.High));
    }

    // In the order PostgreSQL prefers them; Real is apart, as Combined says.
    private enum PostgreSqlNumber
    {
        Smallint,
        Integer,
        Bigint,
        Numeric,
        Real,
        DoublePrecision,
    }
}
