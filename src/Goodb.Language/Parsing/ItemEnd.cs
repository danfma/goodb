using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The one owner of where an item ends, in both <c>.goql</c> and <c>.goml</c> files (090): a new line ends an item,
/// <c>;</c> separates two items on one line (and is accepted silently at line end, alone on the next line after an
/// item, or before <c>}</c>), and <c>,</c> between items of a <c>{ … }</c> block is refused. A parser acts on what
/// <see cref="After"/> says, and compares no lines by itself.
/// </summary>
internal static class ItemEnd
{
    /// <summary>What stands at <paramref name="position"/>, right after the last token of an item.</summary>
    /// <param name="tokens">The tokens of the file.</param>
    /// <param name="position">The first token that is not of the item.</param>
    /// <param name="refusesComma">
    /// Whether a comma there is told as one between two items of a <c>{ … }</c> block. Elsewhere it is a token as any
    /// other.
    /// </param>
    public static AfterItem After(IReadOnlyList<Token> tokens, int position, bool refusesComma)
    {
        var current = tokens[position];

        return current.Kind switch
        {
            TokenKind.Semicolon => AfterItem.Semicolon,
            TokenKind.RightBrace or TokenKind.EndOfFile => AfterItem.Ended,
            TokenKind.Comma when refusesComma => AfterItem.Comma,
            _ when position > 0 && IsNewLine(tokens[position - 1], current) => AfterItem.Ended,
            TokenKind.Cursor => AfterItem.Cursor,
            _ => AfterItem.SameLine,
        };
    }

    /// <summary>Whether <paramref name="current"/> starts on a later line than where <paramref name="previous"/> ended.</summary>
    public static bool IsNewLine(Token previous, Token current) =>
        IsBelow(current, previous.EndLine);

    /// <summary>Whether <paramref name="token"/> starts below <paramref name="line"/>, for what skips the rest of one.</summary>
    public static bool IsBelow(Token token, int line) => token.Line > line;

    /// <summary>
    /// The span between <paramref name="previous"/> and <paramref name="current"/>, where the missing <c>;</c> belongs
    /// (Rule 2). Falls back to <paramref name="current"/> when the tokens are adjacent so the span is never empty.
    /// </summary>
    public static LocationInfo LocationBetween(string filePath, Token previous, Token current)
    {
        var previousEnd = previous.End;

        if (current.Kind != TokenKind.EndOfFile && current.Start > previousEnd)
        {
            return new LocationInfo(
                filePath,
                TextSpan.FromBounds(previousEnd, current.Start),
                new LinePositionSpan(
                    new LinePosition(previous.EndLine, previous.EndColumn),
                    new LinePosition(current.Line, current.Column)
                )
            );
        }

        return TokenLocation.Of(filePath, current);
    }

    /// <summary>The diagnostic for two items on one line with no <c>;</c> between them (<c>ORM655</c>).</summary>
    public static DiagnosticInfo MissingSeparator(string filePath, Token previous, Token current) =>
        new(
            DiagnosticDescriptors.MissingItemSeparator,
            LocationBetween(filePath, previous, current),
            new EquatableArray<string>([DescribeToken(previous), DescribeToken(current)])
        );

    /// <summary>The diagnostic for a comma between items inside <c>{ … }</c> (<c>ORM656</c>).</summary>
    public static DiagnosticInfo Comma(string filePath, Token comma) =>
        new(
            DiagnosticDescriptors.CommaBetweenItems,
            TokenLocation.Of(filePath, comma),
            new EquatableArray<string>([])
        );

    private static string DescribeToken(Token token) =>
        token.Kind switch
        {
            TokenKind.EndOfFile => "end of file",
            TokenKind.String => $"\"{token.Text}\"",
            TokenKind.Parameter => "@" + token.Text,
            _ => token.Text,
        };
}
