using System.Globalization;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Types arithmetic as C# does and turns it into SQL (025 FR-003 to FR-006, FR-017).</summary>
internal sealed class ArithmeticTranslator(PredicateScope scope, PredicateTranslator expressions)
{
    /// <summary>
    /// <paramref name="member"/> <c>+=</c> or <c>-=</c> <paramref name="value"/>. As in C#, the value has to convert
    /// to the member; the result is brought back to it by the assignment.
    /// </summary>
    public Operand? Compound(
        NameExpression member,
        ArithmeticOperator operation,
        Expression value,
        LocationInfo location
    )
    {
        var target = scope.Name(member);

        if (target is null)
        {
            return null;
        }

        var right = expressions.Hinted(value, target.Type);

        if (right is null)
        {
            return null;
        }

        if (target.Type.MixesInstantWith(right.Type))
        {
            scope.Mixed(target, right, location);
            return null;
        }

        var appends =
            operation == ArithmeticOperator.Add
            && target.Type == GoodbType.String
            && right.Type.IsText;

        if (!appends && !right.Type.ConvertsTo(target.Type))
        {
            scope.Invalid(
                location,
                $"a value of type {right.Type} cannot be added to or subtracted from a {target.Type}"
            );

            return null;
        }

        // The right side is one value, also where a dialect writes nothing around its widening.
        var amount =
            right.Sql is ArithmeticExpr ? right with { Sql = new GroupExpr(right.Sql) } : right;

        return Combine(target, operation, amount, value, location);
    }

    public Operand? Arithmetic(ArithmeticExpression arithmetic, GoodbType? expected)
    {
        // A number literal takes its type from the other side, so that side is translated first.
        var literalOnTheLeft =
            PredicateTranslator.IsLiteral(arithmetic.Left)
            && !PredicateTranslator.IsLiteral(arithmetic.Right);

        var first = literalOnTheLeft ? arithmetic.Right : arithmetic.Left;
        var second = literalOnTheLeft ? arithmetic.Left : arithmetic.Right;

        // Only a number takes its type from around the operation: the text of a concatenation is a String also where
        // it is compared with a Char.
        var hinted = Hint(arithmetic, expected);
        var number = hinted is { IsNumeric: true } ? hinted : null;
        var firstOperand = expressions.Hinted(first, number);

        var hint =
            firstOperand is { Type.IsNumeric: true } typed && !PredicateTranslator.IsLiteral(first)
                ? typed.Type
                : number;

        var secondOperand = expressions.Hinted(second, hint);

        if (firstOperand is null || secondOperand is null)
        {
            return null;
        }

        var left = literalOnTheLeft ? secondOperand : firstOperand;
        var right = literalOnTheLeft ? firstOperand : secondOperand;

        return Combine(left, arithmetic.Operator, right, arithmetic.Right, arithmetic.Location);
    }

    private Operand? Combine(
        Operand left,
        ArithmeticOperator operation,
        Operand right,
        Expression divisor,
        LocationInfo location
    )
    {
        var symbol = Symbol(operation);

        // SQLite adds two texts as numbers, so a definition, which both databases run as written, joins none.
        if (
            operation == ArithmeticOperator.Add
            && IsConcatenation(left.Type, right.Type)
            && !scope.IsDefinition
        )
        {
            return new Operand(new ConcatExpr(left.Sql, right.Sql), GoodbType.String)
            {
                CanBeNull = left.CanBeNull || right.CanBeNull,
            };
        }

        if (!left.Type.IsNumeric || !right.Type.IsNumeric)
        {
            scope.Invalid(
                location,
                $"'{symbol}' takes two numbers, not a {left.Type} and a {right.Type}"
            );

            return null;
        }

        if (left.Type.Promoted(right.Type) is not { } type)
        {
            scope.Invalid(
                location,
                $"'{symbol}' does not take a {left.Type} and a {right.Type}, which C# does not combine without a cast"
            );

            return null;
        }

        if (scope.IsDefinition && !ComputesAlike(type))
        {
            scope.Invalid(location, NotAlike(symbol, type));
            return null;
        }

        if (scope.IsDefinition && operation == ArithmeticOperator.Modulo && !type.IsInteger)
        {
            scope.Invalid(location, $"'%' takes whole numbers, not a {type}");
            return null;
        }

        if (operation == ArithmeticOperator.Modulo && type.IsReal)
        {
            scope.Invalid(
                location,
                $"'%' does not take a {type}: PostgreSQL has none and SQLite would drop the fractions"
            );

            return null;
        }

        var isExact = type.IsInteger || type == GoodbType.Decimal;
        var isDivision = operation is ArithmeticOperator.Divide or ArithmeticOperator.Modulo;

        if (isExact && isDivision && IsZero(divisor))
        {
            scope.Invalid(divisor.Location, "a division by zero has no value");
            return null;
        }

        var sql = new ArithmeticExpr(Widened(left, type), operation, Widened(right, type), type);

        return new Operand(sql, type) { CanBeNull = left.CanBeNull || right.CanBeNull };
    }

    public Operand? Negation(NegationExpression negation, GoodbType? expected)
    {
        var operand = expressions.Hinted(negation.Operand, Hint(negation, expected));

        if (operand is null)
        {
            return null;
        }

        if (!operand.Type.IsNumeric)
        {
            scope.Invalid(negation.Location, $"'-' takes a number, not a {operand.Type}");
            return null;
        }

        var type = operand.Type.Promoted(GoodbType.Int)!.Value;

        if (scope.IsDefinition && !ComputesAlike(type))
        {
            scope.Invalid(negation.Location, NotAlike("-", type));
            return null;
        }

        return new Operand(new NegateExpr(Widened(operand, type), type), type)
        {
            CanBeNull = operand.CanBeNull,
        };
    }

    /// <summary><c>&amp;</c> or <c>|</c> of two whole numbers.</summary>
    public Operand? Bits(BitExpression bits)
    {
        var left = expressions.Hinted(bits.Left, GoodbType.Int);
        var right = expressions.Hinted(bits.Right, GoodbType.Int);

        if (left is null || right is null)
        {
            return null;
        }

        if (!left.Type.IsInteger || !right.Type.IsInteger)
        {
            scope.Invalid(
                bits.Location,
                $"'{Symbol(bits.Operator)}' takes whole numbers, not a {left.Type} and a {right.Type}"
            );

            return null;
        }

        var type = left.Type.Promoted(right.Type)!.Value;

        return new Operand(new BitExpr(left.Sql, bits.Operator, right.Sql), type)
        {
            CanBeNull = left.CanBeNull || right.CanBeNull,
        };
    }

    /// <summary>
    /// <c>~</c> of a whole number, or <c>+</c> of a number. <c>+</c> computes nothing, so it takes every number and
    /// is not written: SQLite would compare <c>+column</c> without the type of the column.
    /// </summary>
    public Operand? Prefix(PrefixExpression prefix, GoodbType? expected)
    {
        var operand = expressions.Hinted(prefix.Operand, Hint(prefix, expected));

        if (operand is null)
        {
            return null;
        }

        var isComplement = prefix.Operator == PrefixOperator.Complement;

        if (isComplement ? !operand.Type.IsInteger : !operand.Type.IsNumeric)
        {
            var wanted = isComplement ? "a whole number" : "a number";

            scope.Invalid(
                prefix.Location,
                $"'{Symbol(prefix.Operator)}' takes {wanted}, not a {operand.Type}"
            );

            return null;
        }

        if (!isComplement)
        {
            return operand;
        }

        return operand with
        {
            Sql = new ComplementExpr(operand.Sql),
            Type = operand.Type.Promoted(GoodbType.Int)!.Value,
            Member = null,
        };
    }

    public static string Symbol(BitOperator operation) => operation == BitOperator.And ? "&" : "|";

    public static string Symbol(PrefixOperator operation) =>
        operation == PrefixOperator.Complement ? "~" : "+";

    // A definition holds its literals as written, so a computation over whole numbers alone stays in whole numbers,
    // as in C#, and is converted where it is compared. A wider whole type still says how far it has to reach. One
    // that leaves the type of its literals is not taken as whole numbers, which C# would not compile.
    private GoodbType? Hint(Expression computation, GoodbType? expected) =>
        scope.IsDefinition && expected is { IsInteger: false } && Constant(computation) is not null
            ? null
            : expected;

    // The value of a computation over whole literals, or null when it is none or leaves its type on the way.
    private static (decimal Value, GoodbType Type)? Constant(Expression expression)
    {
        switch (expression)
        {
            case LiteralExpression { Kind: LiteralKind.Number } x:
                var type = LiteralTypes.NaturalType(x.Text);

                return type.IsInteger
                    ? (decimal.Parse(x.Text, CultureInfo.InvariantCulture), type)
                    : null;
            case GroupedExpression x:
                return Constant(x.Inner);
            case NegationExpression x:
                return Constant(x.Operand) is { } negated
                    ? Within(-negated.Value, negated.Type)
                    : null;
            case PrefixExpression x:
                return Constant(x.Operand) is { } prefixed
                    ? Within(
                        x.Operator == PrefixOperator.Complement
                            ? -prefixed.Value - 1
                            : prefixed.Value,
                        prefixed.Type
                    )
                    : null;
            case BitExpression x:
                return Constant(x.Left) is { } first && Constant(x.Right) is { } second
                    ? Within(
                        x.Operator == BitOperator.And
                            ? (long)first.Value & (long)second.Value
                            : (long)first.Value | (long)second.Value,
                        Wider(first.Type, second.Type)
                    )
                    : null;
            case ArithmeticExpression x:
                return Constant(x.Left) is { } left && Constant(x.Right) is { } right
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
            ArithmeticOperator.Multiply => Within(left * right, type),
            _ when right == 0m => Within(0m, type),
            ArithmeticOperator.Divide => Within(decimal.Truncate(left / right), type),
            _ => Within(left % right, type),
        };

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

    // SQLite computes a Decimal, which it stores as text, in floating point, and a Float in double precision.
    private static bool ComputesAlike(GoodbType type) => type.IsInteger || type == GoodbType.Double;

    private static string NotAlike(string symbol, GoodbType type) =>
        $"'{symbol}' on a {type} is not computed alike by the two databases";

    // As in C#, '+' joins two texts of which at least one is a String.
    private static bool IsConcatenation(GoodbType left, GoodbType right) =>
        left.IsText && right.IsText && (left == GoodbType.String || right == GoodbType.String);

    internal static SqlExpr Widened(Operand operand, GoodbType type) =>
        operand.Type == type || !type.IsNumeric
            ? operand.Sql
            : new CastExpr(operand.Sql, operand.Type, type);

    private static bool IsZero(Expression expression) =>
        expression switch
        {
            GroupedExpression group => IsZero(group.Inner),
            PrefixExpression { Operator: PrefixOperator.Plus } plus => IsZero(plus.Operand),
            NegationExpression negation => IsZero(negation.Operand),
            LiteralExpression { Kind: LiteralKind.Number } literal => decimal.TryParse(
                literal.Text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value
            )
                && value == 0m,
            _ => false,
        };

    internal static string Symbol(ArithmeticOperator operation) =>
        operation switch
        {
            ArithmeticOperator.Add => "+",
            ArithmeticOperator.Subtract => "-",
            ArithmeticOperator.Multiply => "*",
            ArithmeticOperator.Divide => "/",
            _ => "%",
        };
}
