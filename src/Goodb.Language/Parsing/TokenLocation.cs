using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Where a token, or a run of tokens, is in its file.</summary>
internal static class TokenLocation
{
    public static LocationInfo Of(string filePath, Token token) => Between(filePath, token, token);

    public static LocationInfo Between(string filePath, Token first, Token last) =>
        new(
            filePath,
            new TextSpan(first.Start, last.Start + LengthOf(last) - first.Start),
            new LinePositionSpan(new LinePosition(first.Line, first.Column), EndOf(last))
        );

    private static LinePosition EndOf(Token token) =>
        token.EndOnAnotherLine ?? new LinePosition(token.Line, token.Column + LengthOf(token));

    // The end of the file has no character, and is shown as one.
    private static int LengthOf(Token token) => token.Length == 0 ? 1 : token.Length;
}
