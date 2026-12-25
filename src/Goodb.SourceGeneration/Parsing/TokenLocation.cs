using Goodb.SourceGeneration.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Where a token stands in its file, as a diagnostic says it.</summary>
internal static class TokenLocation
{
    public static LocationInfo Of(string filePath, Token token)
    {
        var length = token.Length == 0 ? 1 : token.Length;

        return new LocationInfo(
            filePath,
            new TextSpan(token.Start, length),
            new LinePositionSpan(
                new LinePosition(token.Line, token.Column),
                new LinePosition(token.Line, token.Column + length)
            )
        );
    }
}
