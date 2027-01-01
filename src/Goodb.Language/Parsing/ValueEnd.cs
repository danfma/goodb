using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Where a value that is a word alone, as <c>null</c>, ends.</summary>
internal static class ValueEnd
{
    /// <summary>
    /// Whether what follows the token at <paramref name="position"/> goes on with no expression: a closing mark, or the
    /// next assignment, of a row that may well be named as an operator is.
    /// </summary>
    public static bool IsAfter(IReadOnlyList<Token> tokens, int position)
    {
        var next = At(tokens, position + 1);

        return next.Kind switch
        {
            TokenKind.RightBrace
            or TokenKind.RightBracket
            or TokenKind.RightParen
            or TokenKind.Comma
            or TokenKind.Semicolon
            or TokenKind.EndOfFile => true,
            TokenKind.Identifier => At(tokens, position + 2).Kind
                is TokenKind.Dot
                    or TokenKind.Equals
                    or TokenKind.Colon
                || next.Text is not ("is" or "in" or "like" or "not")
                || (
                    ItemEnd.IsNewLine(At(tokens, position), next)
                    && ItemEnd.IsNewLine(next, At(tokens, position + 2))
                ),
            // What starts a value, and goes on with none, is of the next item on a new line (090), as is what is asked about.
            TokenKind.LeftParen
            or TokenKind.Bang
            or TokenKind.Number
            or TokenKind.String
            or TokenKind.Cursor => ItemEnd.IsNewLine(At(tokens, position), next),
            _ => false,
        };
    }

    private static Token At(IReadOnlyList<Token> tokens, int position) =>
        tokens[System.Math.Min(position, tokens.Count - 1)];
}
