using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Reads the tokens of a <c>check (…)</c> expression.</summary>
internal static class CheckExpression
{
    /// <summary>
    /// The member that the literal at <paramref name="index"/> is compared with, or null. Neither side may be part
    /// of an arithmetic expression, which has the value of no member.
    /// </summary>
    public static string? ComparedMember(EquatableArray<CheckToken> tokens, int index)
    {
        var start = IsSign(tokens, index - 1) ? index - 1 : index;
        var end = index;

        while (
            IsKind(tokens, start - 1, CheckTokenKind.LParen)
            && IsKind(tokens, end + 1, CheckTokenKind.RParen)
        )
        {
            start--;
            end++;
        }

        if (IsComparison(tokens, start - 1))
        {
            return IsArithmetic(tokens, end + 1) ? null : Operand(tokens, start - 1, step: -1);
        }

        return IsComparison(tokens, end + 1) && !IsArithmetic(tokens, start - 1)
            ? Operand(tokens, end + 1, step: 1)
            : null;
    }

    /// <summary>Whether the token at <paramref name="index"/> is a comparison operator.</summary>
    public static bool IsComparison(EquatableArray<CheckToken> tokens, int index) =>
        index >= 0
        && index < tokens.Count
        && tokens[index].Text is "=" or "<>" or "<" or "<=" or ">" or ">=";

    /// <summary>
    /// The member that one side of the comparison at <paramref name="comparison"/> is, parentheses around it
    /// included, or null. A group that holds more than a member is a value of its own.
    /// </summary>
    public static string? Operand(EquatableArray<CheckToken> tokens, int comparison, int step)
    {
        var near = comparison + step;
        var far = GroupEnd(tokens, near, step);

        if (far < 0 || IsArithmetic(tokens, far + step))
        {
            return null;
        }

        var (first, last) = step < 0 ? (far, near) : (near, far);

        while (
            IsKind(tokens, first, CheckTokenKind.LParen)
            && IsKind(tokens, last, CheckTokenKind.RParen)
        )
        {
            first++;
            last--;
        }

        return first == last && IsKind(tokens, first, CheckTokenKind.Identifier)
            ? tokens[first].Text
            : null;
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

    private static bool IsArithmetic(EquatableArray<CheckToken> tokens, int index) =>
        index >= 0 && index < tokens.Count && tokens[index].Text is "+" or "-" or "*" or "/" or "%";

    private static bool IsKind(EquatableArray<CheckToken> tokens, int index, CheckTokenKind kind) =>
        index >= 0 && index < tokens.Count && tokens[index].Kind == kind;

    // Where the operand that starts at `near` ends, walking away from its operator: the token itself, or the
    // parenthesis that pairs with it.
    private static int GroupEnd(EquatableArray<CheckToken> tokens, int near, int step)
    {
        var opening = step < 0 ? CheckTokenKind.RParen : CheckTokenKind.LParen;
        var closing = step < 0 ? CheckTokenKind.LParen : CheckTokenKind.RParen;
        var depth = 0;

        for (var i = near; i >= 0 && i < tokens.Count; i += step)
        {
            if (tokens[i].Kind == opening)
            {
                depth++;
            }
            else if (tokens[i].Kind == closing)
            {
                depth--;
            }

            if (depth <= 0)
            {
                return depth < 0 ? -1 : i;
            }
        }

        return -1;
    }
}
