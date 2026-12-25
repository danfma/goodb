using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Reads a <c>check (…)</c> expression as the databases do, and says why one of them could not run it, or would
/// compute something else than the other. The operators bind as in SQL, from <c>||</c> down to a sign.
/// </summary>
internal sealed class CheckCondition
{
    // Each level is a few frames of the stack, and a compiler that overflows it dies.
    private const int MaxNesting = 128;

    private readonly EquatableArray<CheckToken> _tokens;
    private readonly IReadOnlyList<PropertyModel> _members;

    private int _position;
    private int _depth;
    private string? _problem;

    private CheckCondition(EquatableArray<CheckToken> tokens, IReadOnlyList<PropertyModel> members)
    {
        _tokens = tokens;
        _members = members;
    }

    private enum Kind
    {
        Condition,
        Number,
        NumberLiteral,
        TextLiteral,
        Member,
    }

    /// <summary>What is wrong with the expression, or null.</summary>
    public static string? Problem(
        EquatableArray<CheckToken> tokens,
        IReadOnlyList<PropertyModel> members
    )
    {
        var condition = new CheckCondition(tokens, members);
        var value = condition.Or();

        if (condition._position < tokens.Count)
        {
            condition.Fail($"'{condition.Current}' is not expected there");
        }

        condition.RequireCondition(value);

        return condition._problem;
    }

    private string Current => _position < _tokens.Count ? _tokens[_position].Text : string.Empty;

    private Operand Or() => Connected("OR", And);

    private Operand And() => Connected("AND", Not);

    private Operand Connected(string connective, System.Func<Operand> next)
    {
        var value = next();

        while (Take(connective))
        {
            RequireCondition(value);
            RequireCondition(next());
            value = Operand.Condition;
        }

        return value;
    }

    private Operand Not()
    {
        if (!Take("NOT"))
        {
            return Comparison();
        }

        RequireCondition(Nested(Not));

        return Operand.Condition;
    }

    // PostgreSQL does not chain comparisons, so there is at most one.
    private Operand Comparison()
    {
        var left = Bits();

        if (!CheckExpression.IsComparison(_tokens, _position))
        {
            return left;
        }

        _position++;
        RequireComparable(left, Bits());

        return Operand.Condition;
    }

    private Operand Bits()
    {
        var value = Sum();

        while (Current is "&" or "|")
        {
            var symbol = Current;
            _position++;
            RequireInteger(value, symbol);
            RequireInteger(Sum(), symbol);
            value = Operand.WholeNumber;
        }

        return value;
    }

    private Operand Sum() => Arithmetic(Product, "+", "-");

    private Operand Product() => Arithmetic(Signed, "*", "/", "%");

    private Operand Arithmetic(System.Func<Operand> next, params string[] symbols)
    {
        var value = next();

        while (symbols.Contains(Current))
        {
            var symbol = Current;
            _position++;

            var other = next();
            RequireNumber(value, symbol);
            RequireNumber(other, symbol);

            // PostgreSQL has no remainder of a double, and SQLite cuts both sides to whole numbers first.
            if (symbol == "%")
            {
                RequireInteger(value, symbol);
                RequireInteger(other, symbol);
            }

            value = Operand.Computed(value, other);
        }

        return value;
    }

    private Operand Signed()
    {
        var symbol = Current;

        if (symbol is not ("-" or "+" or "~"))
        {
            return Primary();
        }

        _position++;
        var value = Nested(Signed);

        if (symbol == "~")
        {
            RequireInteger(value, symbol);
        }
        else
        {
            RequireNumber(value, symbol);
        }

        return Operand.Computed(value, value);
    }

    private Operand Primary()
    {
        if (_position >= _tokens.Count)
        {
            Fail("a value is missing at the end");

            return Operand.Condition;
        }

        var token = _tokens[_position++];

        switch (token.Kind)
        {
            case CheckTokenKind.Number:
                return new Operand(Kind.NumberLiteral, token.Text, token.Text);
            case CheckTokenKind.String:
                return new Operand(Kind.TextLiteral, "String", $"\"{token.Text}\"");
            case CheckTokenKind.Identifier:
                // An unknown name is ORM031, which is reported before.
                var member = _members.FirstOrDefault(x => x.Name == token.Text);

                return new Operand(Kind.Member, member?.DslType ?? string.Empty, token.Text);
            case CheckTokenKind.LParen:
                var inner = Nested(Or);

                if (!Take(")"))
                {
                    Fail("')' is missing");
                }

                return inner;
            default:
                Fail($"a value is expected where '{token.Text}' is");

                return Operand.Condition;
        }
    }

    // What is nested too deeply is left unread.
    private Operand Nested(System.Func<Operand> next)
    {
        if (_depth == MaxNesting)
        {
            Fail($"it is nested more than {MaxNesting} deep");
            _position = _tokens.Count;

            return Operand.Condition;
        }

        _depth++;
        var value = next();
        _depth--;

        return value;
    }

    private bool Take(string symbol)
    {
        if (Current != symbol || _tokens[_position].Kind == CheckTokenKind.String)
        {
            return false;
        }

        _position++;

        return true;
    }

    private void RequireCondition(Operand value)
    {
        if (!value.IsCondition)
        {
            Fail($"{value} is not a condition");
        }
    }

    private void RequireNumber(Operand value, string symbol)
    {
        if (!value.IsNumber)
        {
            Fail($"'{symbol}' takes numbers, not {value}");
        }
    }

    private void RequireInteger(Operand value, string symbol)
    {
        if (!value.IsInteger)
        {
            Fail($"'{symbol}' takes whole numbers, not {value}");
        }
    }

    private void RequireComparable(Operand left, Operand right)
    {
        var comparable =
            (left.IsCondition && right.IsCondition)
            || (left.IsNumber && right.IsNumber)
            || IsWritten(left, right)
            || IsWritten(right, left)
            || (
                left.Kind == Kind.Member
                && right.Kind == Kind.Member
                && ValueComparison.Compares(left.DslType, right.DslType)
            );

        if (!comparable)
        {
            Fail($"{left} does not compare with {right}");
        }
    }

    // A text literal is a text, or the way a value of the member it is compared with is written.
    private static bool IsWritten(Operand literal, Operand other) =>
        literal.Kind == Kind.TextLiteral
        && (
            other.Kind == Kind.TextLiteral
            || other.Kind == Kind.Member
                && other.DslType
                    is not ("Bool" or "Byte" or "Short" or "Int" or "Long" or "Float" or "Double")
        );

    // Only the first problem is told: what follows from it would be noise.
    private void Fail(string problem) => _problem ??= problem;

    private readonly record struct Operand(Kind Kind, string DslType, string Text)
    {
        public static Operand Condition => new(Kind.Condition, "Bool", "a condition");

        public static Operand WholeNumber => new(Kind.Number, "Long", "a number");

        public bool IsCondition => Kind == Kind.Condition || DslType == "Bool";

        public bool IsNumber =>
            Kind is Kind.Number or Kind.NumberLiteral
            || (Kind == Kind.Member && ValueComparison.IsNumber(DslType));

        public bool IsInteger =>
            Kind switch
            {
                Kind.NumberLiteral => !Text.Contains("."),
                Kind.Number or Kind.Member => DslType is "Byte" or "Short" or "Int" or "Long",
                _ => false,
            };

        private bool IsFloating => DslType is "Float" or "Double";

        // Whole only when both sides are. '&', '|', '~' and '%' need to know, for the databases differ on a fraction.
        public static Operand Computed(Operand left, Operand right)
        {
            if (left.IsInteger && right.IsInteger)
            {
                return WholeNumber;
            }

            return left.IsFloating || right.IsFloating
                ? new(Kind.Number, "Double", "a number with a fraction")
                : new(Kind.Number, "Decimal", "a number with a fraction");
        }

        public override string ToString() =>
            Kind == Kind.Member ? $"the {DslType} '{Text}'"
            : Kind is Kind.Condition or Kind.Number ? Text
            : $"the literal {Text}";
    }
}
