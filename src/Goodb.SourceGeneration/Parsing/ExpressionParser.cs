using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Parses the expressions of units and of <c>check</c> (016 FR-001 to FR-008, 025 FR-001). From the tightest:
/// <c>! -</c>, <c>* / %</c>, <c>+ -</c>, comparison, <c>&amp;&amp;</c>, <c>||</c>. Comparisons do not chain. The
/// expression ends at the first token that cannot continue it, which the caller reads next. A <c>check</c> does not
/// compute, so <paramref name="computes"/> is false there and arithmetic is refused.
/// </summary>
internal sealed class ExpressionParser(
    string filePath,
    IReadOnlyList<Token> tokens,
    int position,
    List<DiagnosticInfo> diagnostics,
    System.Func<string, string> decodeText,
    ICollection<string> parameterNames,
    bool computes
)
{
    /// <summary>The index of the first token after what was parsed.</summary>
    public int Position { get; private set; } = position;

    private Token Current => tokens[Position];

    private Token Next => tokens[System.Math.Min(Position + 1, tokens.Count - 1)];

    /// <summary>Returns the expression, or <see langword="null"/> after reporting why there is none.</summary>
    public Expression? Parse() => ParseOr();

    private Expression? ParseOr()
    {
        var left = ParseAnd();

        while (left is not null && Current.Kind == TokenKind.PipePipe)
        {
            var location = Take();
            var right = ParseAnd();

            left = right is null
                ? null
                : new LogicalExpression(LogicalOperator.Or, left, right, location);
        }

        return left;
    }

    private Expression? ParseAnd()
    {
        var left = ParseComparison();

        while (left is not null && Current.Kind == TokenKind.AmpAmp)
        {
            var location = Take();
            var right = ParseComparison();

            left = right is null
                ? null
                : new LogicalExpression(LogicalOperator.And, left, right, location);
        }

        return left;
    }

    private Expression? ParseComparison()
    {
        var start = Current;
        var left = ParseAdditive();

        if (left is null)
        {
            return null;
        }

        if (left is NotExpression && StartsTest())
        {
            return Fail(
                start,
                "'!' before a comparison is ambiguous; write '!(a == b)' or '(!a) == b'"
            );
        }

        if (IsWord("is"))
        {
            return ParseNullTest(left);
        }

        if (StartsMembership())
        {
            return ParseMembership(left);
        }

        if (OperatorAt(Current) is not { } comparison)
        {
            return ReportAfterOperand(left);
        }

        var operatorToken = Current;
        Position++;

        if (IsWord("null"))
        {
            var replacement = comparison == ComparisonOperator.NotEqual ? "is not null" : "is null";

            return Fail(
                operatorToken,
                $"'{operatorToken.Text} null' does not test for a missing value; write '{replacement}'"
            );
        }

        var rightStart = Current;
        var right = ParseAdditive();

        if (right is null)
        {
            return null;
        }

        if (right is NotExpression)
        {
            return Fail(rightStart, "'!' inside a comparison is ambiguous; write '(!a)'");
        }

        if (StartsTest())
        {
            return Fail(Current, "comparisons do not chain; add parentheses");
        }

        var result = new ComparisonExpression(
            left,
            comparison,
            right,
            TokenLocation.Of(filePath, operatorToken)
        );

        return ReportAfterOperand(result);
    }

    private Expression? ParseNullTest(Expression operand)
    {
        var location = Take();
        var negated = IsWord("not");

        if (negated)
        {
            Position++;
        }

        if (!IsWord("null"))
        {
            return Fail(Current, "'is' is followed by 'null' or 'not null'");
        }

        Position++;

        return ReportAfterOperand(new NullTestExpression(operand, negated, location));
    }

    private Expression? ParseMembership(Expression operand)
    {
        var negated = IsWord("not");
        var location = Take();

        if (negated)
        {
            Position++;
        }

        if (Current.Kind == TokenKind.Parameter)
        {
            var name = Current.Text;
            var parameter = new ParameterExpression(name, Take());

            return ReportAfterMembership(
                new MembershipExpression(operand, parameter, default, negated, location)
            );
        }

        return ParseList() is { } items
            ? ReportAfterMembership(
                new MembershipExpression(operand, null, items, negated, location)
            )
            : null;
    }

    private EquatableArray<LiteralExpression>? ParseList()
    {
        // 'in ids' is a list parameter written without its prefix.
        if (Current.Kind == TokenKind.Identifier && parameterNames.Contains(Current.Text))
        {
            Report(DiagnosticDescriptors.UnprefixedParameter, Current, Current.Text);
            return null;
        }

        if (Current.Kind != TokenKind.LeftBracket)
        {
            Fail(Current, "'in' takes a list in brackets, such as '[1, 2]', or a list parameter");
            return null;
        }

        Position++;
        var items = new List<LiteralExpression>();

        while (Current.Kind != TokenKind.RightBracket)
        {
            var start = Current;

            switch (ParsePrimary())
            {
                case null:
                    return null;
                case LiteralExpression literal:
                    items.Add(literal);
                    break;
                default:
                    Fail(
                        start,
                        "a list in brackets holds literals; pass other values as a list parameter"
                    );

                    return null;
            }

            if (Current.Kind == TokenKind.Comma && Next.Kind != TokenKind.RightBracket)
            {
                Position++;
            }
            else if (Current.Kind != TokenKind.RightBracket)
            {
                Fail(Current, $"expected ',' and a value, or ']', but found '{Describe(Current)}'");
                return null;
            }
        }

        Position++;

        return new EquatableArray<LiteralExpression>([.. items]);
    }

    private Expression? ReportAfterMembership(Expression expression) =>
        StartsTest()
            ? Fail(Current, "comparisons do not chain; add parentheses")
            : ReportAfterOperand(expression);

    // What may follow is '&&', '||', ')' or the next clause; the other spellings people try get their replacement.
    private Expression? ReportAfterOperand(Expression expression)
    {
        if (IsWord("and") || IsWord("or"))
        {
            return Removed(
                $"keyword connective '{Current.Text}' was removed; use '&&' (and) or '||' (or)"
            );
        }

        if (Current.Kind == TokenKind.Equals)
        {
            return Removed("single '=' is assignment; use '==' for equality comparison");
        }

        if (!computes && (AdditiveAt(Current) ?? MultiplicativeAt(Current)) is not null)
        {
            return Fail(
                Current,
                $"arithmetic ('{Current.Text}') is not supported in an expression"
            );
        }

        return expression;
    }

    private Expression? ParseAdditive()
    {
        var left = ParseMultiplicative();

        while (computes && left is not null && AdditiveAt(Current) is { } operation)
        {
            var location = Take();
            var right = ParseMultiplicative();

            left = right is null
                ? null
                : new ArithmeticExpression(left, operation, right, location);
        }

        return left;
    }

    private Expression? ParseMultiplicative()
    {
        var left = ParseUnary();

        while (computes && left is not null && MultiplicativeAt(Current) is { } operation)
        {
            var location = Take();
            var right = ParseUnary();

            left = right is null
                ? null
                : new ArithmeticExpression(left, operation, right, location);
        }

        return left;
    }

    private Expression? ParseUnary()
    {
        // '- 1' is a literal, which ParsePrimary reads.
        if (computes && Current.Kind == TokenKind.Minus && Next.Kind != TokenKind.Number)
        {
            var location = Take();
            var negated = ParseUnary();

            return negated is null ? null : new NegationExpression(negated, location);
        }

        if (Current.Kind != TokenKind.Bang)
        {
            return ParsePrimary();
        }

        var bang = Current;
        Position++;

        if (Current.Kind is not (TokenKind.LeftParen or TokenKind.Identifier))
        {
            var suggestion =
                Current.Kind == TokenKind.Parameter ? $"'@{Current.Text} == false'" : "'!( … )'";

            return Fail(bang, $"'!' applies to a boolean member or to '( … )'; write {suggestion}");
        }

        var operand = ParsePrimary();

        return operand is null
            ? null
            : new NotExpression(operand, TokenLocation.Of(filePath, bang));
    }

    private Expression? ParsePrimary()
    {
        var token = Current;

        switch (token.Kind)
        {
            case TokenKind.LeftParen:
                return ParseGroup();
            case TokenKind.Parameter:
                return new ParameterExpression(token.Text, Take());
            case TokenKind.String:
                return new LiteralExpression(LiteralKind.Text, decodeText(token.Text), Take());
            case TokenKind.Number:
                return new LiteralExpression(LiteralKind.Number, token.Text, Take());
            case TokenKind.Minus when Next.Kind == TokenKind.Number:
                var number = Next;
                Position += 2;

                return new LiteralExpression(
                    LiteralKind.Number,
                    "-" + number.Text,
                    TokenLocation.Between(filePath, token, number)
                );
            case TokenKind.Identifier:
                return ParseWordOrName();
            case TokenKind.Dot:
                return Removed(
                    "leading-dot members ('.field') were removed; use alias-qualified members like 'u.field'"
                );
            default:
                return Fail(
                    token,
                    $"expected a member, a parameter or a literal but found '{Describe(token)}'"
                );
        }
    }

    private Expression? ParseGroup()
    {
        var open = Current;
        Position++;
        var inner = ParseOr();

        if (inner is null)
        {
            return null;
        }

        if (Current.Kind != TokenKind.RightParen)
        {
            return Fail(Current, $"expected ')' but found '{Describe(Current)}'");
        }

        var close = Current;
        Position++;

        return new GroupedExpression(inner, TokenLocation.Between(filePath, open, close));
    }

    private Expression? ParseWordOrName()
    {
        var first = Current;

        if (Next.Kind != TokenKind.Dot)
        {
            switch (first.Text)
            {
                case "true" or "false":
                    return new LiteralExpression(LiteralKind.Boolean, first.Text, Take());
                case "null":
                    return Fail(first, "'null' is only written in 'is null' and 'is not null'");
                case "not" when Next.Kind is TokenKind.Identifier or TokenKind.LeftParen:
                    return Removed("'not' is not a logical operator; use '!'");
            }
        }

        var segments = new List<NameSegment> { new(first.Text, Take()) };
        var last = first;

        while (Current.Kind == TokenKind.Dot)
        {
            Position++;

            if (Current.Kind != TokenKind.Identifier)
            {
                return Fail(Current, "expected a member name after '.'");
            }

            last = Current;
            segments.Add(new NameSegment(last.Text, Take()));
        }

        return new NameExpression(
            new EquatableArray<NameSegment>([.. segments]),
            TokenLocation.Between(filePath, first, last)
        );
    }

    private bool StartsTest() =>
        OperatorAt(Current) is not null || IsWord("is") || StartsMembership();

    private bool StartsMembership() =>
        IsWord("in") || (IsWord("not") && Next.Kind == TokenKind.Identifier && Next.Text == "in");

    private bool IsWord(string word) =>
        Current.Kind == TokenKind.Identifier && Current.Text == word;

    // Consumes the current token and returns where it was.
    private LocationInfo Take()
    {
        var location = TokenLocation.Of(filePath, Current);
        Position++;

        return location;
    }

    private Expression? Fail(Token at, string message) =>
        Report(DiagnosticDescriptors.SyntaxError, at, message);

    private Expression? Removed(string message) =>
        Report(DiagnosticDescriptors.RemovedSyntax, Current, message);

    private Expression? Report(DiagnosticDescriptor descriptor, Token at, string message)
    {
        diagnostics.Add(
            new DiagnosticInfo(
                descriptor,
                TokenLocation.Of(filePath, at),
                new EquatableArray<string>([message])
            )
        );

        return null;
    }

    private static ArithmeticOperator? AdditiveAt(Token token) =>
        token.Kind switch
        {
            TokenKind.Plus => ArithmeticOperator.Add,
            TokenKind.Minus => ArithmeticOperator.Subtract,
            _ => null,
        };

    private static ArithmeticOperator? MultiplicativeAt(Token token) =>
        token.Kind switch
        {
            TokenKind.Star => ArithmeticOperator.Multiply,
            TokenKind.Slash => ArithmeticOperator.Divide,
            TokenKind.Percent => ArithmeticOperator.Modulo,
            _ => null,
        };

    private static ComparisonOperator? OperatorAt(Token token) =>
        token.Kind switch
        {
            TokenKind.EqualEqual => ComparisonOperator.Equal,
            TokenKind.BangEqual => ComparisonOperator.NotEqual,
            TokenKind.LeftAngle => ComparisonOperator.Less,
            TokenKind.LessEqual => ComparisonOperator.LessOrEqual,
            TokenKind.RightAngle => ComparisonOperator.Greater,
            TokenKind.GreaterEqual => ComparisonOperator.GreaterOrEqual,
            _ => null,
        };

    private static string Describe(Token token) =>
        token.Kind == TokenKind.EndOfFile ? "end of file" : token.Text;
}
