using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Reads the tokens of a <c>check (…)</c> expression.</summary>
internal static class CheckExpression
{
    /// <summary>The member that the literal at <paramref name="index"/> is compared with, or null.</summary>
    public static string? ComparedMember(EquatableArray<CheckToken> tokens, int index) =>
        Beyond(tokens, index, step: -1) ?? Beyond(tokens, index, step: 1);

    // The identifier on the other side of the comparison operator next to the operand, past any parentheses.
    private static string? Beyond(EquatableArray<CheckToken> tokens, int operand, int step)
    {
        var comparison = SkipParentheses(tokens, operand + step, step);

        if (
            comparison < 0
            || tokens[comparison].Text is not ("=" or "<>" or "<" or "<=" or ">" or ">=")
        )
        {
            return null;
        }

        var other = SkipParentheses(tokens, comparison + step, step);

        return other >= 0 && tokens[other].Kind == CheckTokenKind.Identifier
            ? tokens[other].Text
            : null;
    }

    private static int SkipParentheses(EquatableArray<CheckToken> tokens, int index, int step)
    {
        while (
            index >= 0
            && index < tokens.Count
            && tokens[index].Kind is (CheckTokenKind.LParen or CheckTokenKind.RParen)
        )
        {
            index += step;
        }

        return index < tokens.Count ? index : -1;
    }
}
