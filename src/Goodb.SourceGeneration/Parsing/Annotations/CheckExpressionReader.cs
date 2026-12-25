namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// Captures the boolean expression of a check as classified tokens. Operators are mapped to their SQL spelling here
/// (no convention needed); identifiers are resolved to columns at emit time. There is no relationship navigation.
/// </summary>
internal static class CheckExpressionReader
{
    /// <summary>Reads up to the <c>)</c> that closes the call, or the <c>,</c> before a named argument, and leaves it.</summary>
    public static List<CheckToken> Read(TokenStream tokens)
    {
        var expression = new List<CheckToken>();
        var depth = 0;

        while (!tokens.IsAtEnd)
        {
            var kind = tokens.Current.Kind;

            if (depth == 0 && kind is (TokenKind.RightParen or TokenKind.Comma))
            {
                break;
            }

            depth += kind switch
            {
                TokenKind.LeftParen => 1,
                TokenKind.RightParen => -1,
                _ => 0,
            };

            if (kind == TokenKind.Dot)
            {
                tokens.Error("relationship navigation is not allowed in a check expression");
            }
            else
            {
                expression.Add(Classify(tokens.Current));
            }

            tokens.Advance();
        }

        return expression;
    }

    private static CheckToken Classify(Token token) =>
        token.Kind switch
        {
            TokenKind.LeftParen => new CheckToken(CheckTokenKind.LParen, "("),
            TokenKind.RightParen => new CheckToken(CheckTokenKind.RParen, ")"),
            TokenKind.Identifier => new CheckToken(CheckTokenKind.Identifier, token.Text),
            TokenKind.Number => new CheckToken(CheckTokenKind.Number, token.Text),
            TokenKind.String => new CheckToken(CheckTokenKind.String, token.Text),
            _ => new CheckToken(CheckTokenKind.Operator, SqlOperator(token)),
        };

    private static string SqlOperator(Token token) =>
        token.Kind switch
        {
            TokenKind.EqualEqual => "=",
            TokenKind.Equals => "=",
            TokenKind.BangEqual => "<>",
            TokenKind.AmpAmp => "AND",
            TokenKind.PipePipe => "OR",
            TokenKind.Bang => "NOT",
            _ => token.Text, // <=, >=, <, > carry through unchanged
        };
}
