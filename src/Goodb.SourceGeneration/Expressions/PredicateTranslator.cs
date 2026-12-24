using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>
/// Types an expression and turns it into SQL (016 FR-007). What the names mean comes from the
/// <see cref="PredicateScope"/>, so <c>where</c> and <c>check</c> follow one set of rules (FR-008).
/// </summary>
internal sealed class PredicateTranslator(PredicateScope scope)
{
    /// <summary>Returns the SQL condition, or <see langword="null"/> after reporting why there is none.</summary>
    public SqlExpr? Condition(Expression expression)
    {
        var operand = Translate(expression, GoodbType.Bool);

        if (operand is null)
        {
            return null;
        }

        if (operand.Type != GoodbType.Bool)
        {
            scope.Invalid(
                expression.Location,
                $"this is a value of type {operand.Type}, not a condition; compare it with something"
            );

            return null;
        }

        return operand.Sql;
    }

    private Operand? Translate(
        Expression expression,
        GoodbType? expected,
        PropertyModel? against = null
    ) =>
        expression switch
        {
            LogicalExpression x => Logical(x),
            NotExpression x => Not(x),
            GroupedExpression x => Grouped(x, expected, against),
            ComparisonExpression x => Comparison(x),
            NullTestExpression x => NullTest(x),
            ArithmeticExpression x => Arithmetic(x, expected),
            NegationExpression x => Negation(x, expected),
            CallExpression x => Call(x),
            PropertyExpression x => Property(x),
            LikeExpression x => Like(x),
            ChoiceExpression x => Choice(x, expected),
            CoalesceExpression x => Coalesce(x, expected),
            MembershipExpression x => Membership(x),
            NameExpression x => Name(x),
            ParameterExpression x => scope.Parameter(x),
            LiteralExpression x => Literal(x, expected, against),
            _ => throw new System.NotSupportedException(
                $"Unknown expression: {expression.GetType().Name}"
            ),
        };

    /// <summary>
    /// A value computed for a place of type <paramref name="expected"/>, which gives its number literals their type.
    /// </summary>
    public Operand? Value(Expression expression, GoodbType expected) =>
        Hinted(expression, expected);

    /// <summary>The SQL of a value that the statement stores or returns.</summary>
    public static SqlExpr Output(Operand operand) =>
        operand.Type == GoodbType.Decimal && IsComputed(operand.Sql)
            ? new FitExpr(operand.Sql)
            : operand.Sql;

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

        var right = Hinted(value, target.Type);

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

        return Combine(target, operation, right, value, location);
    }

    private Operand? Arithmetic(ArithmeticExpression arithmetic, GoodbType? expected)
    {
        // A number literal takes its type from the other side, so that side is translated first.
        var literalOnTheLeft = IsLiteral(arithmetic.Left) && !IsLiteral(arithmetic.Right);

        var first = literalOnTheLeft ? arithmetic.Right : arithmetic.Left;
        var second = literalOnTheLeft ? arithmetic.Left : arithmetic.Right;

        var firstOperand = Hinted(first, expected);

        var hint =
            firstOperand is { Type.IsNumeric: true } typed && !IsLiteral(first)
                ? typed.Type
                : expected;

        var secondOperand = Hinted(second, hint);

        if (firstOperand is null || secondOperand is null)
        {
            return null;
        }

        var left = literalOnTheLeft ? secondOperand : firstOperand;
        var right = literalOnTheLeft ? firstOperand : secondOperand;

        return Combine(left, arithmetic.Operator, right, arithmetic.Right, arithmetic.Location);
    }

    // A number literal takes 'hint' when it is a value of it, and otherwise its own type (025 FR-004).
    private Operand? Hinted(Expression expression, GoodbType? hint)
    {
        var numberHint = hint is { IsNumeric: true } ? hint : null;

        return expression switch
        {
            LiteralExpression { Kind: LiteralKind.Number } x => scope.Literal(
                x,
                numberHint is { } type && Fits(x.Text, type) ? type : ArithmeticType(x.Text)
            ),
            GroupedExpression x => Hinted(x.Inner, hint) is { } inner
                ? inner with
                {
                    Sql = new GroupExpr(inner.Sql),
                }
                : null,
            _ => Translate(expression, hint),
        };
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

        if (operation == ArithmeticOperator.Add && IsConcatenation(left.Type, right.Type))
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

        var sql = new ArithmeticExpr(
            Converted(left, type),
            operation,
            Converted(right, type),
            type
        );

        return new Operand(sql, type) { CanBeNull = left.CanBeNull || right.CanBeNull };
    }

    private Operand? Negation(NegationExpression negation, GoodbType? expected)
    {
        var operand = Hinted(negation.Operand, expected);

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

        return new Operand(new NegateExpr(Converted(operand, type), type), type)
        {
            CanBeNull = operand.CanBeNull,
        };
    }

    // As in C#, '+' joins two texts of which at least one is a String.
    private static bool IsConcatenation(GoodbType left, GoodbType right) =>
        left.IsText && right.IsText && (left == GoodbType.String || right == GoodbType.String);

    private static SqlExpr Converted(Operand operand, GoodbType type) =>
        operand.Type == type || !type.IsNumeric
            ? operand.Sql
            : new CastExpr(operand.Sql, operand.Type, type);

    // SQLite keeps a Decimal as text, so what it computes or binds as another number is made text before it meets
    // one; a column of another type beside a computed Decimal too, or SQLite would compare them as doubles.
    private static SqlExpr Compared(Operand operand, Operand other, GoodbType compared) =>
        compared == GoodbType.Decimal
        && operand.Type != compared
        && (IsComputed(operand.Sql) || IsComputed(other.Sql))
            ? new CastExpr(operand.Sql, operand.Type, compared)
            : operand.Sql;

    private static bool IsComputed(SqlExpr sql) =>
        sql switch
        {
            GroupExpr group => IsComputed(group.Inner),
            ColumnExpr or ParamExpr => false,
            _ => true,
        };

    private static bool IsZero(Expression expression) =>
        expression switch
        {
            GroupedExpression group => IsZero(group.Inner),
            LiteralExpression { Kind: LiteralKind.Number } literal => decimal.TryParse(
                literal.Text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value
            )
                && value == 0m,
            _ => false,
        };

    // C# reads a whole number as an integer type and one with a fraction as a double.
    private static GoodbType ArithmeticType(string text) =>
        text.Contains(".") ? GoodbType.Double : NaturalType(text);

    private static string Symbol(ArithmeticOperator operation) =>
        operation switch
        {
            ArithmeticOperator.Add => "+",
            ArithmeticOperator.Subtract => "-",
            ArithmeticOperator.Multiply => "*",
            ArithmeticOperator.Divide => "/",
            _ => "%",
        };

    /// <summary>The value a result or a key is made of, with its own type.</summary>
    public Operand? Read(Expression expression) => Translate(expression, expected: null);

    // 'alias.member.Length' is written like a path, so it is one until no member is found under that name.
    private Operand? Name(NameExpression name)
    {
        if (!scope.EndsInLength(name))
        {
            return scope.Name(name);
        }

        var receiver = scope.Name(
            name with
            {
                Segments = new EquatableArray<NameSegment>([
                    .. name.Segments.Take(name.Segments.Count - 1),
                ]),
            }
        );

        return receiver is null
            ? null
            : Length(receiver, name.Segments[name.Segments.Count - 1].Location);
    }

    private Operand? Property(PropertyExpression property)
    {
        var receiver = Translate(property.Receiver, expected: null);

        if (receiver is null)
        {
            return null;
        }

        if (property.Name != "Length")
        {
            scope.Invalid(
                property.Location,
                $"'{property.Name}' is not a property of a value; a String has 'Length'"
            );

            return null;
        }

        return Length(receiver, property.Location);
    }

    private Operand? Length(Operand receiver, LocationInfo location)
    {
        if (receiver.Type != GoodbType.String)
        {
            scope.Invalid(
                location,
                $"'Length' is a property of a String, not of a {receiver.Type}"
            );
            return null;
        }

        return new Operand(new TextFunctionExpr(TextFunction.Length, receiver.Sql), GoodbType.Int)
        {
            CanBeNull = receiver.CanBeNull,
        };
    }

    private Operand? Call(CallExpression call)
    {
        var function = call.Method switch
        {
            "Contains" => TextFunction.Contains,
            "StartsWith" => TextFunction.StartsWith,
            "EndsWith" => TextFunction.EndsWith,
            "ToLower" => TextFunction.ToLower,
            "ToUpper" => TextFunction.ToUpper,
            "Trim" => TextFunction.Trim,
            _ => (TextFunction?)null,
        };

        if (function is not { } known)
        {
            scope.Invalid(
                call.Location,
                $"'{call.Method}' is not a method; a String has 'Contains', 'StartsWith', 'EndsWith', 'ToLower', 'ToUpper' and 'Trim'"
            );

            return null;
        }

        var looks =
            known is TextFunction.Contains or TextFunction.StartsWith or TextFunction.EndsWith;

        var arguments = looks ? 1 : 0;

        if (call.Arguments.Count != arguments)
        {
            scope.Invalid(
                call.Location,
                $"'{call.Method}' takes {(looks ? "one argument" : "no argument")}"
            );

            return null;
        }

        var receiver = Translate(call.Receiver, expected: null);

        if (receiver is null)
        {
            return null;
        }

        if (receiver.Type != GoodbType.String)
        {
            scope.Invalid(
                call.Location,
                $"'{call.Method}' is a method of a String, not of a {receiver.Type}"
            );

            return null;
        }

        return looks ? Search(call, known, receiver) : Transformed(call, known, receiver);
    }

    private Operand? Search(CallExpression call, TextFunction function, Operand receiver)
    {
        var written = call.Arguments[0];
        var argument = Translate(written, GoodbType.String);

        if (argument is null)
        {
            return null;
        }

        if (!argument.Type.IsText)
        {
            scope.Invalid(
                written.Location,
                $"'{call.Method}' looks for a text, not for a {argument.Type}"
            );

            return null;
        }

        return new Operand(
            new TextFunctionExpr(function, receiver.Sql, argument.Sql),
            GoodbType.Bool
        )
        {
            CanBeNull = receiver.CanBeNull || argument.CanBeNull,
        };
    }

    private Operand Transformed(CallExpression call, TextFunction function, Operand receiver)
    {
        if (function is TextFunction.ToLower or TextFunction.ToUpper)
        {
            scope.Report(DiagnosticDescriptors.AsciiOnlyCase, call.Location, call.Method);
        }

        return new Operand(new TextFunctionExpr(function, receiver.Sql), GoodbType.String)
        {
            CanBeNull = receiver.CanBeNull,
        };
    }

    private Operand? Like(LikeExpression like)
    {
        var operand = Translate(like.Operand, expected: null);

        if (operand is null)
        {
            return null;
        }

        if (operand.Type != GoodbType.String)
        {
            scope.Invalid(like.Location, $"'like' matches a String, not a {operand.Type}");
            return null;
        }

        if (Unwrapped(like.Pattern) is not LiteralExpression { Kind: LiteralKind.Text } literal)
        {
            scope.Invalid(
                like.Pattern.Location,
                "'like' takes a literal pattern; for a value use 'Contains' or 'StartsWith'"
            );

            return null;
        }

        if (!LikePattern.TryParse(literal.Text, out var pattern, out var problem))
        {
            scope.Invalid(literal.Location, problem);
            return null;
        }

        return new Operand(new LikeExpr(operand.Sql, pattern), GoodbType.Bool)
        {
            CanBeNull = operand.CanBeNull,
        };
    }

    private Operand? Choice(ChoiceExpression choice, GoodbType? expected)
    {
        var condition = Condition(choice.Condition);
        var (then, otherwise) = Pair(choice.Then, choice.Otherwise, expected);

        if (condition is null || then is null || otherwise is null)
        {
            return null;
        }

        if (Common(then, otherwise, choice.Location) is not { } type)
        {
            return null;
        }

        var sql = new CaseExpr(condition, Converted(then, type), Converted(otherwise, type));

        return new Operand(sql, type) { CanBeNull = then.CanBeNull || otherwise.CanBeNull };
    }

    private Operand? Coalesce(CoalesceExpression coalesce, GoodbType? expected)
    {
        var (value, fallback) = Pair(coalesce.Left, coalesce.Right, expected);

        if (value is null || fallback is null)
        {
            return null;
        }

        if (!value.CanBeNull && value.Type != GoodbType.String)
        {
            scope.Invalid(
                coalesce.Location,
                $"'??' takes a value that can be null on its left, and this {value.Type} cannot"
            );

            return null;
        }

        if (Common(value, fallback, coalesce.Location) is not { } type)
        {
            return null;
        }

        var sql = new CoalesceExpr(Converted(value, type), Converted(fallback, type));

        return new Operand(sql, type) { CanBeNull = value.CanBeNull && fallback.CanBeNull };
    }

    // Two values that have to be of one type: a literal takes it from the other one.
    private (Operand? First, Operand? Second) Pair(
        Expression first,
        Expression second,
        GoodbType? expected
    )
    {
        if (IsLiteral(first) && !IsLiteral(second))
        {
            var (typed, literal) = Pair(second, first, expected);

            return (literal, typed);
        }

        var one = Typed(first, expected);
        var other = Typed(second, one is not null && !IsLiteral(first) ? one.Type : expected);

        return (one, other);
    }

    // A number literal keeps its own type where the hint cannot hold it, and so does any other literal.
    private Operand? Typed(Expression expression, GoodbType? hint) =>
        Unwrapped(expression) is LiteralExpression { Kind: not LiteralKind.Number }
            ? Translate(expression, hint)
            : Hinted(expression, hint);

    private GoodbType? Common(Operand first, Operand second, LocationInfo location)
    {
        if (first.Type.MixesInstantWith(second.Type))
        {
            scope.Mixed(first, second, location);
            return null;
        }

        if (first.Type.ConvertsTo(second.Type))
        {
            return second.Type;
        }

        if (second.Type.ConvertsTo(first.Type))
        {
            return first.Type;
        }

        scope.Invalid(
            location,
            $"the two values are a {first.Type} and a {second.Type}, which C# does not take as one type without a cast"
        );

        return null;
    }

    private static Expression Unwrapped(Expression expression) =>
        expression is GroupedExpression group ? Unwrapped(group.Inner) : expression;

    private Operand? Logical(LogicalExpression logical)
    {
        var left = Condition(logical.Left);
        var right = Condition(logical.Right);

        return left is null || right is null
            ? null
            : new Operand(new LogicalExpr(logical.Operator, left, right), GoodbType.Bool);
    }

    private Operand? Not(NotExpression not)
    {
        var operand = Condition(not.Operand);

        return operand is null ? null : new Operand(new NotExpr(operand), GoodbType.Bool);
    }

    private Operand? Grouped(GroupedExpression group, GoodbType? expected, PropertyModel? against)
    {
        var inner = Translate(group.Inner, expected, against);

        return inner is null ? null : inner with { Sql = new GroupExpr(inner.Sql) };
    }

    private Operand? NullTest(NullTestExpression test)
    {
        if (test.Operand is not NameExpression name)
        {
            scope.Invalid(test.Operand.Location, "only a member can be tested for 'null'");
            return null;
        }

        var operand = scope.Name(name);

        return operand is null
            ? null
            : new Operand(new IsNullExpr(operand.Sql, test.Negated), GoodbType.Bool);
    }

    private Operand? Membership(MembershipExpression membership)
    {
        var operand = Translate(membership.Operand, expected: null);

        if (operand is null)
        {
            return null;
        }

        if (!operand.Type.IsComparable)
        {
            scope.Unsupported(
                operand.Member,
                operand.Type,
                ComparisonOperator.Equal,
                membership.Location
            );

            return null;
        }

        return membership.Parameter is { } parameter
            ? InList(operand, parameter, membership.Negated)
            : InLiterals(operand, membership);
    }

    private Operand? InList(Operand operand, ParameterExpression parameter, bool negated)
    {
        var list = scope.ListParameter(parameter);

        if (list?.Sql is not ParamExpr bind)
        {
            return null;
        }

        if (operand.Type.MixesInstantWith(list.Type))
        {
            scope.Mixed(operand, list, parameter.Location);

            return null;
        }

        if (!operand.Type.IsCompatibleWith(list.Type))
        {
            scope.Invalid(
                parameter.Location,
                $"a value of type {operand.Type} cannot be in a list of {list.Type}"
            );

            return null;
        }

        var compared = operand.Type.ComparedWith(list.Type);

        return new Operand(
            new InListExpr(Compared(operand, list, compared), bind, negated, compared),
            GoodbType.Bool
        );
    }

    private Operand? InLiterals(Operand operand, MembershipExpression membership)
    {
        var items = new List<SqlExpr>();
        var failed = false;

        foreach (var literal in membership.Items)
        {
            var item = Literal(literal, operand.Type, operand.Member);

            if (item is null)
            {
                failed = true;
                continue;
            }

            if (!operand.Type.IsCompatibleWith(item.Type))
            {
                scope.Invalid(
                    literal.Location,
                    $"a value of type {operand.Type} cannot be in a list of {item.Type}"
                );

                failed = true;
            }

            items.Add(item.Sql);
        }

        return failed
            ? null
            : new Operand(
                new InExpr(
                    Compared(operand, operand, operand.Type),
                    items,
                    membership.Negated,
                    operand.Type
                ),
                GoodbType.Bool
            );
    }

    private Operand? Comparison(ComparisonExpression comparison)
    {
        // A literal takes its type from the other side, so that side is translated first.
        var literalOnTheLeft = IsLiteral(comparison.Left) && !IsLiteral(comparison.Right);
        var first = literalOnTheLeft ? comparison.Right : comparison.Left;
        var second = literalOnTheLeft ? comparison.Left : comparison.Right;

        var firstOperand = Translate(first, expected: null);

        // Two literals each keep their own type: typing one by the other would make the order they are written matter.
        var expected = IsLiteral(first) && IsLiteral(second) ? null : firstOperand?.Type;
        var secondOperand = Translate(second, expected, firstOperand?.Member);

        if (firstOperand is null || secondOperand is null)
        {
            return null;
        }

        var left = literalOnTheLeft ? secondOperand : firstOperand;
        var right = literalOnTheLeft ? firstOperand : secondOperand;

        if (left.Type.MixesInstantWith(right.Type))
        {
            scope.Mixed(left, right, comparison.Location);

            return null;
        }

        if (!left.Type.IsCompatibleWith(right.Type))
        {
            scope.Invalid(
                comparison.Location,
                $"a value of type {left.Type} cannot be compared with a value of type {right.Type}"
            );

            return null;
        }

        var isEquality =
            comparison.Operator is ComparisonOperator.Equal or ComparisonOperator.NotEqual;

        var isSupported = isEquality ? left.Type.IsComparable : left.Type.IsSortable;

        if (!isSupported)
        {
            scope.Unsupported(
                left.Member ?? right.Member,
                left.Type,
                comparison.Operator,
                comparison.Location
            );

            return null;
        }

        var compared = left.Type.ComparedWith(right.Type);

        var sql = new ComparisonExpr(
            Compared(left, right, compared),
            comparison.Operator,
            Compared(right, left, compared),
            compared
        );

        return new Operand(sql, GoodbType.Bool);
    }

    private Operand? Literal(LiteralExpression literal, GoodbType? expected, PropertyModel? against)
    {
        var type = LiteralType(literal, expected);

        if (type is null)
        {
            scope.Refused(literal, expected, against);
            return null;
        }

        return scope.Literal(literal, type.Value);
    }

    // The type the literal has where 'expected' is wanted, or null when it cannot be one.
    private GoodbType? LiteralType(LiteralExpression literal, GoodbType? expected)
    {
        switch (literal.Kind)
        {
            case LiteralKind.Boolean:
                return expected is null || expected == GoodbType.Bool ? GoodbType.Bool : null;
            case LiteralKind.Text:
                return TextType(literal.Text, expected);
            default:
                return NumberType(literal.Text, expected);
        }
    }

    private GoodbType? TextType(string text, GoodbType? expected)
    {
        if (expected is not { } type)
        {
            return GoodbType.String;
        }

        var fits =
            type.IsJson
            || type.Name == "String"
            || (type.Name == "Char" && text.Length == 1)
            || (scope.DatabaseParsesText && DatabaseReads(text, type));

        return fits ? type : null;
    }

    // A DateTime has to say which instant it is and a LocalDateTime must not; the database reads the other forms.
    private static bool DatabaseReads(string text, GoodbType type) =>
        type.Name switch
        {
            "DateTime" => InstantLiteral.TryParse(text, out _),
            "LocalDateTime" => LocalDateTimeLiteral.TryParse(text, out _),
            _ => type.IsTemporal || type.Name == "Uuid",
        };

    private static GoodbType? NumberType(string text, GoodbType? expected)
    {
        var type = expected ?? NaturalType(text);

        return type.IsNumeric && Fits(text, type) ? type : null;
    }

    private static GoodbType NaturalType(string text) =>
        Fits(text, GoodbType.Int) ? GoodbType.Int
        : Fits(text, GoodbType.Long) ? GoodbType.Long
        : GoodbType.Decimal;

    private static bool Fits(string text, GoodbType type)
    {
        const NumberStyles integer = NumberStyles.AllowLeadingSign;
        var invariant = CultureInfo.InvariantCulture;

        return type.Name switch
        {
            "Byte" => byte.TryParse(text, integer, invariant, out _),
            "Short" => short.TryParse(text, integer, invariant, out _),
            "Int" => int.TryParse(text, integer, invariant, out _),
            "Long" => long.TryParse(text, integer, invariant, out _),
            "Decimal" => decimal.TryParse(text, NumberStyles.Float, invariant, out _),
            "Float" or "Double" => RealLiteral.IsInRange(text, type.Name),
            _ => true,
        };
    }

    private static bool IsLiteral(Expression expression) =>
        expression is LiteralExpression
        || (expression is GroupedExpression group && IsLiteral(group.Inner));
}
