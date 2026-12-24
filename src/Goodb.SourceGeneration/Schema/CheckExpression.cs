using System.Collections.Generic;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Reads the tokens of a <c>check (…)</c> expression.</summary>
internal static class CheckExpression
{
    /// <summary>
    /// The member that the literal at <paramref name="index"/> is compared with, or null. Neither side may be part
    /// of an arithmetic expression, which has the value of no member.
    /// </summary>
    public static string? ComparedMember(EquatableArray<CheckToken> tokens, int index) =>
        Beyond(tokens, index, step: -1) ?? Beyond(tokens, index, step: 1);

    /// <summary>
    /// The tokens between the logical operators of the expression: each part compares values with one another.
    /// </summary>
    public static IEnumerable<IReadOnlyList<CheckToken>> Comparisons(
        EquatableArray<CheckToken> tokens
    )
    {
        var comparison = new List<CheckToken>();

        foreach (var token in tokens)
        {
            if (token.Kind == CheckTokenKind.Operator && token.Text is "AND" or "OR")
            {
                yield return comparison;
                comparison = [];
            }
            else
            {
                comparison.Add(token);
            }
        }

        yield return comparison;
    }

    /// <summary>
    /// Whether the token at <paramref name="index"/> is the minus of a negative number: the lexer keeps it apart.
    /// </summary>
    public static bool IsSign(EquatableArray<CheckToken> tokens, int index) =>
        index >= 0
        && index + 1 < tokens.Count
        && tokens[index].Text == "-"
        && tokens[index + 1].Kind == CheckTokenKind.Number
        && (
            index == 0
            || tokens[index - 1].Kind is (CheckTokenKind.Operator or CheckTokenKind.LParen)
        );

    // The identifier on the other side of the comparison operator next to the operand, past any parentheses.
    private static string? Beyond(EquatableArray<CheckToken> tokens, int operand, int step)
    {
        var sign = IsSign(tokens, operand - 1) ? operand - 1 : operand;
        var near = step < 0 ? sign : operand;
        var far = step < 0 ? operand : sign;
        var comparison = SkipParentheses(tokens, near + step, step);

        if (
            comparison < 0
            || tokens[comparison].Text is not ("=" or "<>" or "<" or "<=" or ">" or ">=")
            || IsArithmetic(tokens, SkipParentheses(tokens, far - step, -step))
        )
        {
            return null;
        }

        var other = SkipParentheses(tokens, comparison + step, step);

        return
            other >= 0
            && tokens[other].Kind == CheckTokenKind.Identifier
            && !IsArithmetic(tokens, SkipParentheses(tokens, other + step, step))
            ? tokens[other].Text
            : null;
    }

    private static bool IsArithmetic(EquatableArray<CheckToken> tokens, int index) =>
        index >= 0 && tokens[index].Text is "+" or "-" or "*" or "/" or "%";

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
