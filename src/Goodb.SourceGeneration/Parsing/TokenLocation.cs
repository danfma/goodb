using Goodb.SourceGeneration.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Where a token, or a run of tokens, is in its file.</summary>
internal static class TokenLocation
{
    public static LocationInfo Of(string filePath, Token token) => Between(filePath, token, token);

    public static LocationInfo Between(string filePath, Token first, Token last)
    {
        var length = last.Start + (last.Length == 0 ? 1 : last.Length) - first.Start;

        return new LocationInfo(
            filePath,
            new TextSpan(first.Start, length),
            new LinePositionSpan(
                new LinePosition(first.Line, first.Column),
                new LinePosition(last.Line, last.Column + (last.Length == 0 ? 1 : last.Length))
            )
        );
    }
}
