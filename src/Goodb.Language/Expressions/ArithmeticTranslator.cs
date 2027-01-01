using System.Globalization;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Types arithmetic as C# does and turns it into SQL (025 FR-003 to FR-006, FR-017).</summary>
internal sealed class ArithmeticTranslator(PredicateScope scope, PredicateTranslator expressions)
{
    private readonly DateArithmetic _dates = new(scope);
    private readonly DurationArithmetic _durations = new(scope, expressions);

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

        if (_durations.Find(value) is { } duration)
        {
            return _durations.Compound(target, member.Path, operation, duration, location);
        }

        var isDate = target.Type == GoodbType.Date;

        var right = expressions.Hinted(
            value,
            isDate ? DateArithmetic.HintBesideDate(value) : target.Type
        );

        if (right is null)
        {
            return null;
        }

        if (isDate)
        {
            return _dates.Compound(target, operation, right, location);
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
                $"a value of type {right.TypeName} cannot be added to or subtracted from a {target.TypeName}"
                    + (
                        target.Type.IsTemporal && right.Type.IsNumeric
                            ? DateArithmetic.UnknownUnit
                                + DateArithmetic.AdviceOfNumber(
                                    target.Type,
                                    member.Path,
                                    Symbol(operation),
                                    right.Type,
                                    DateArithmetic.TextOf(value)
                                )
                            : string.Empty
                    )
            );

            return null;
        }

        // The right side is one value, also where a dialect writes nothing around its widening.
        var amount =
            right.Sql is ArithmeticExpr ? right with { Sql = new GroupExpr(right.Sql) } : right;

        return Combine(target, operation, amount, value, location);
    }

    /// <summary>A duration where nothing is moved by it, which is refused (126).</summary>
    public Operand? DurationAlone(FunctionExpression call) => _durations.Alone(call);

    public Operand? Arithmetic(ArithmeticExpression arithmetic, GoodbType? expected) =>
        _durations.HasOne(arithmetic)
            ? _durations.Combine(arithmetic, expected)
            : OfValues(arithmetic, expected);

    private Operand? OfValues(ArithmeticExpression arithmetic, GoodbType? expected)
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
            : firstOperand?.Type == GoodbType.Date ? DateArithmetic.HintBesideDate(second)
            : number;

        var secondOperand = expressions.Hinted(second, hint);

        if (firstOperand is null || secondOperand is null)
        {
            return null;
        }

        var left = literalOnTheLeft ? secondOperand : firstOperand;
        var right = literalOnTheLeft ? firstOperand : secondOperand;

        return DateArithmetic.Judges(left, right)
            ? _dates.Combine(left, right, arithmetic)
            : Combine(left, arithmetic.Operator, right, arithmetic.Right, arithmetic.Location);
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

        // SQLite adds two texts as numbers, so a definition that both databases run as written joins none.
        if (
            operation == ArithmeticOperator.Add
            && IsConcatenation(left.Type, right.Type)
            && (!scope.IsDefinition || scope.IsForPostgreSqlAlone)
        )
        {
            return new Operand(new ConcatExpr(left.Sql, right.Sql), GoodbType.String)
            {
                Absence = left.Absence | right.Absence,
            };
        }

        if (!left.Type.IsNumeric || !right.Type.IsNumeric)
        {
            scope.Invalid(
                location,
                $"'{symbol}' takes two numbers, not a {left.TypeName} and a {right.TypeName}"
            );

            return null;
        }

        if (left.Type.Promoted(right.Type) is not { } type)
        {
            scope.Invalid(
                location,
                $"'{symbol}' does not take a {left.TypeName} and a {right.TypeName}, which C# does not combine without a cast"
            );

            return null;
        }

        if (IsNotDefinable(type))
        {
            scope.Invalid(location, NotDefinable(symbol, type));
            return null;
        }

        // PostgreSQL has '%' for its numeric too, which SQLite would compute in floating point.
        if (
            scope.IsDefinition
            && operation == ArithmeticOperator.Modulo
            && !type.IsInteger
            && !(scope.IsForPostgreSqlAlone && type == GoodbType.Decimal)
        )
        {
            var wanted = scope.IsForPostgreSqlAlone
                ? "whole numbers or a Decimal"
                : "whole numbers";

            scope.Invalid(location, $"'%' takes {wanted}, not a {type}");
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

        if (isExact && isDivision && (right.Constant == 0m || IsZero(divisor)))
        {
            scope.Invalid(divisor.Location, "a division by zero has no value");
            return null;
        }

        var sql = new ArithmeticExpr(Widened(left, type), operation, Widened(right, type), type);
        var computed = new Operand(sql, type) { Absence = left.Absence | right.Absence };

        if (!type.IsInteger || left.Constant is not { } first || right.Constant is not { } second)
        {
            return computed;
        }

        return WholeConstant.Computed(operation, first, second, type) is { } value
            ? computed with
            {
                Constant = value,
            }
            : Overflow($"{Written(first)} {symbol} {Written(second)}", type, location);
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
            scope.Invalid(negation.Location, $"'-' takes a number, not a {operand.TypeName}");
            return null;
        }

        var type = operand.Type.Promoted(GoodbType.Int)!.Value;

        if (IsNotDefinable(type))
        {
            scope.Invalid(negation.Location, NotDefinable("-", type));
            return null;
        }

        var negated = new Operand(new NegateExpr(Widened(operand, type), type), type)
        {
            Absence = operand.Absence,
        };

        if (!type.IsInteger || operand.Constant is not { } constant)
        {
            return negated;
        }

        return WholeConstant.Negated(constant, type) is { } value
            ? negated with
            {
                Constant = value,
            }
            : Overflow($"-({Written(constant)})", type, negation.Location);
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
                $"'{Symbol(bits.Operator)}' takes whole numbers, not a {left.TypeName} and a {right.TypeName}"
            );

            return null;
        }

        var type = left.Type.Promoted(right.Type)!.Value;

        return new Operand(new BitExpr(left.Sql, bits.Operator, right.Sql), type)
        {
            Absence = left.Absence | right.Absence,
            Constant =
                left.Constant is { } first && right.Constant is { } second
                    ? WholeConstant.Combined(bits.Operator, first, second)
                    : null,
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
                $"'{Symbol(prefix.Operator)}' takes {wanted}, not a {operand.TypeName}"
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
            Scalar = null,
            Converted = null,
            Constant = operand.Constant is { } value ? WholeConstant.Complemented(value) : null,
        };
    }

    public static string Symbol(BitOperator operation) => operation == BitOperator.And ? "&" : "|";

    public static string Symbol(PrefixOperator operation) =>
        operation == PrefixOperator.Complement ? "~" : "+";

    // C# refuses to compile it, and PostgreSQL to run it. No suffix writes a Long, so the number itself is what a
    // wider type can be written as.
    private Operand? Overflow(string computation, GoodbType type, LocationInfo location)
    {
        var remedy =
            type == GoodbType.Long
                ? "no whole type is wider, so write a smaller number"
                : "GoodbQL has no suffix for a Long, but a number beyond Int is one: write the result as one "
                    + "number where a Long is taken";

        scope.Invalid(
            location,
            $"'{computation}' is beyond the range of {type}, in which it is computed; {remedy}"
        );

        return null;
    }

    // A definition holds its literals as written, so a computation over whole numbers alone stays in whole numbers,
    // as in C#, and is converted where it is compared. A wider whole type still says how far it has to reach. One
    // that leaves the type of its literals is computed in a Double where one is expected. For a Decimal or a
    // Float it stays whole, and is refused for the overflow as C# refuses it.
    private GoodbType? Hint(Expression computation, GoodbType? expected) =>
        scope.IsDefinition
        && expected is { IsInteger: false } wanted
        && IsWhole(computation, wanted)
            ? null
            : expected;

    private static bool IsWhole(Expression computation, GoodbType expected) =>
        expected.IsNumeric && !ComputesAlike(expected)
            ? WholeConstant.IsOfWholeNumbers(computation)
            : WholeConstant.Is(computation);

    private static string Written(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    // SQLite computes a Decimal, which it stores as text, in floating point, and a Float in double precision.
    internal static bool ComputesAlike(GoodbType type) =>
        type.IsInteger || type == GoodbType.Double;

    // PostgreSQL alone computes every number of a definition as C# does, except a Float with anything else than a
    // Float, which it computes in double precision.
    private bool IsNotDefinable(GoodbType type) =>
        scope.IsDefinition
        && (scope.IsForPostgreSqlAlone ? type.Name == "Float" : !ComputesAlike(type));

    private string NotDefinable(string symbol, GoodbType type) =>
        scope.IsForPostgreSqlAlone
            ? $"'{symbol}' on a {type} is not computed as a {type}: PostgreSQL computes it with a whole number or "
                + "a literal in double precision"
            : $"'{symbol}' on a {type} is not computed alike by the two databases";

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
            JsonValueExpression { Keys.Count: 0 } cast => IsZero(cast.Document),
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
