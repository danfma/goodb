using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Shared line-ending rules for items in both <c>.goql</c> and <c>.goml</c> files (090): a new line ends an item,
/// <c>;</c> separates two items on one line (and is accepted silently at line end, alone on the next line after an
/// item, or before <c>}</c>), and <c>,</c> between items of a <c>{ … }</c> block is refused.
/// </summary>
internal static class ItemEnd
{
    /// <summary>Whether <paramref name="current"/> starts on a later line than where <paramref name="previous"/> ended.</summary>
    public static bool IsNewLine(Token previous, Token current) => current.Line > previous.EndLine;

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
