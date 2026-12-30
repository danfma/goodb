using System.Collections.Generic;
using System.Text;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Formats the <c>ORM105</c> replacement suggestion for a removed PascalCase aggregate method call (087), preserving
/// the names of the query as written.
/// </summary>
internal static class RemovedAggregateSuggestion
{
    /// <summary>
    /// Returns the removed form text and the suggested replacement text for a call such as
    /// <c>c.orders.Sum(o =&gt; o.total)</c> or <c>(from o in Order where o.paid select o).Count()</c>.
    /// </summary>
    public static (string Removed, string Replacement) For(
        IReadOnlyList<Token> tokens,
        int receiverStart,
        int receiverEnd,
        AggregateKind kind,
        string methodName,
        int openParen,
        int closeParen
    )
    {
        var function = AggregateFunctions.NameOf(kind);
        var receiverText = JoinTokens(tokens, receiverStart, receiverEnd);

        var removed =
            closeParen > openParen
                ? JoinTokens(tokens, receiverStart, closeParen + 1)
                : $"{receiverText}.{methodName}(…)";

        var argStart = openParen + 1;
        var argEnd = closeParen;
        var hasArgs = argStart < argEnd;

        var replacement = IsParenthesizedQuery(tokens, receiverStart, receiverEnd)
            ? ForQuery(tokens, receiverStart + 1, receiverEnd - 1, kind, function, argStart, argEnd)
            : ForCollection(tokens, receiverText, kind, function, argStart, argEnd, hasArgs);

        return ($"'{removed}'", $"'{replacement}'");
    }

    private static string ForCollection(
        IReadOnlyList<Token> tokens,
        string receiverText,
        AggregateKind kind,
        string function,
        int argStart,
        int argEnd,
        bool hasArgs
    )
    {
        if (!hasArgs)
        {
            return kind == AggregateKind.All
                ? $"all(from x in {receiverText} select …)"
                : $"{function}({receiverText})";
        }

        if (TryReadLambda(tokens, argStart, argEnd, out var parameter, out var body))
        {
            var clause = AggregateFunctions.ShapeOf(kind).AcceptsBareCollection
                ? "where"
                : "select";

            return $"{function}(from {parameter} in {receiverText} {clause} {body})";
        }

        var fallback = AggregateFunctions.ShapeOf(kind).AcceptsBareCollection
            ? "where …"
            : "select …";

        return $"{function}(from x in {receiverText} {fallback})";
    }

    private static string ForQuery(
        IReadOnlyList<Token> tokens,
        int innerStart,
        int innerEnd,
        AggregateKind kind,
        string function,
        int argStart,
        int argEnd
    )
    {
        var alias =
            innerStart + 1 < innerEnd && tokens[innerStart + 1].Kind == TokenKind.Identifier
                ? tokens[innerStart + 1].Text
                : null;

        var selectIndex = FindTopLevelSelect(tokens, innerStart, innerEnd);
        var hasArgs = argStart < argEnd;

        if (!hasArgs)
        {
            if (
                AggregateFunctions.ShapeOf(kind).AcceptsBareCollection
                && selectIndex >= 0
                && SelectsBareAlias(tokens, selectIndex, innerEnd, alias)
            )
            {
                var withoutSelect = JoinTokens(tokens, innerStart, selectIndex);

                return $"{function}({withoutSelect})";
            }

            var inner = JoinTokens(tokens, innerStart, innerEnd);

            return $"{function}({inner})";
        }

        if (!TryReadLambda(tokens, argStart, argEnd, out var parameter, out var body))
        {
            var inner = JoinTokens(tokens, innerStart, innerEnd);

            return $"{function}({inner})";
        }

        var clause = AggregateFunctions.ShapeOf(kind).AcceptsBareCollection ? "where" : "select";

        if (selectIndex >= 0 && SelectsBareAlias(tokens, selectIndex, innerEnd, alias))
        {
            var prefix = JoinTokens(tokens, innerStart, selectIndex);

            var rewrittenBody =
                alias is not null && parameter != alias
                    ? ReplaceIdentifier(tokens, argStart + 2, argEnd, parameter, alias)
                    : body;

            return $"{function}({prefix} {clause} {rewrittenBody})";
        }

        if (selectIndex >= 0 && !IsSelectDistinct(tokens, selectIndex, innerEnd))
        {
            var prefix = JoinTokens(tokens, innerStart, selectIndex);
            var selected = JoinTokens(tokens, selectIndex + 1, innerEnd);

            return $"{function}({prefix} let {parameter} = {selected} {clause} {body})";
        }

        var full = JoinTokens(tokens, innerStart, innerEnd);

        return $"{function}({full})";
    }

    private static bool IsParenthesizedQuery(IReadOnlyList<Token> tokens, int start, int end) =>
        end - start >= 5
        && tokens[start].Kind == TokenKind.LeftParen
        && tokens[end - 1].Kind == TokenKind.RightParen
        && tokens[start + 1] is { Kind: TokenKind.Identifier, Text: "from" }
        && tokens[start + 2].Kind == TokenKind.Identifier
        && tokens[start + 3] is { Kind: TokenKind.Identifier, Text: "in" };

    private static bool TryReadLambda(
        IReadOnlyList<Token> tokens,
        int start,
        int end,
        out string parameter,
        out string body
    )
    {
        if (
            end - start >= 3
            && tokens[start].Kind == TokenKind.Identifier
            && tokens[start + 1].Kind == TokenKind.FatArrow
        )
        {
            parameter = tokens[start].Text;
            body = JoinTokens(tokens, start + 2, end);

            return true;
        }

        parameter = string.Empty;
        body = string.Empty;

        return false;
    }

    private static int FindTopLevelSelect(IReadOnlyList<Token> tokens, int start, int end)
    {
        var depth = 0;

        for (var i = start; i < end; i++)
        {
            switch (tokens[i].Kind)
            {
                case TokenKind.LeftParen:
                case TokenKind.LeftBrace:
                case TokenKind.LeftBracket:
                    depth++;
                    break;
                case TokenKind.RightParen:
                case TokenKind.RightBrace:
                case TokenKind.RightBracket:
                    depth--;
                    break;
                case TokenKind.Identifier when depth == 0 && tokens[i].Text == "select":
                    return i;
            }
        }

        return -1;
    }

    private static bool IsSelectDistinct(IReadOnlyList<Token> tokens, int selectIndex, int end) =>
        selectIndex + 1 < end
        && tokens[selectIndex + 1] is { Kind: TokenKind.Identifier, Text: "distinct" };

    private static bool SelectsBareAlias(
        IReadOnlyList<Token> tokens,
        int selectIndex,
        int end,
        string? alias
    ) =>
        alias is not null
        && selectIndex + 2 == end
        && tokens[selectIndex + 1] is { Kind: TokenKind.Identifier } selected
        && selected.Text == alias;

    private static string ReplaceIdentifier(
        IReadOnlyList<Token> tokens,
        int start,
        int end,
        string oldName,
        string newName
    )
    {
        var result = new StringBuilder();

        for (var i = start; i < end; i++)
        {
            var token = tokens[i];

            var isQualifiedName =
                i > start
                && tokens[i - 1].Kind
                    is TokenKind.Dot
                        or TokenKind.QuestionDot
                        or TokenKind.DoubleColon;

            var isFunctionCall = i + 1 < end && tokens[i + 1].Kind == TokenKind.LeftParen;

            var text =
                token.Kind == TokenKind.Identifier
                && !isQualifiedName
                && !isFunctionCall
                && token.Text == oldName
                    ? newName
                    : Written(token);

            if (i > start && NeedsSpace(tokens[i - 1], token))
            {
                result.Append(' ');
            }

            result.Append(text);
        }

        return result.ToString();
    }

    /// <summary>The tokens as one line of text, with the spaces that the language is written with.</summary>
    internal static string JoinTokens(IReadOnlyList<Token> tokens, int start, int end)
    {
        var result = new StringBuilder();

        for (var i = start; i < end; i++)
        {
            if (i > start && NeedsSpace(tokens[i - 1], tokens[i]))
            {
                result.Append(' ');
            }

            result.Append(Written(tokens[i]));
        }

        return result.ToString();
    }

    // The lexer keeps a text without its quotes, with its escapes as they are, and a name of '@' without that sign.
    private static string Written(Token token) =>
        token.Kind switch
        {
            TokenKind.String => $"\"{token.Text}\"",
            TokenKind.Parameter => $"@{token.Text}",
            _ => token.Text,
        };

    private static bool NeedsSpace(Token previous, Token current)
    {
        if (
            previous.Kind
            is TokenKind.LeftParen
                or TokenKind.LeftBracket
                or TokenKind.Dot
                or TokenKind.QuestionDot
                or TokenKind.DoubleColon
                or TokenKind.Bang
        )
        {
            return false;
        }

        if (
            current.Kind
            is TokenKind.RightParen
                or TokenKind.RightBracket
                or TokenKind.Dot
                or TokenKind.QuestionDot
                or TokenKind.DoubleColon
                or TokenKind.Comma
                or TokenKind.Semicolon
                or TokenKind.Colon
        )
        {
            return false;
        }

        if (
            current.Kind == TokenKind.LeftParen
            && previous.Kind == TokenKind.Identifier
            && previous.Text is not ("where" or "select" or "in" or "on" or "let" or "return")
        )
        {
            return false;
        }

        if (current.Kind == TokenKind.LeftBracket)
        {
            return false;
        }

        return true;
    }
}
