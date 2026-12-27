using System.Collections.Generic;
using System.IO;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Warns of a text of a file that has a CRLF written in it (<c>ORM530</c>): the text keeps the line ends of the file,
/// which Git may change when it checks the file out. It leaves a carriage return alone as it is, and so no one is warned. The value of the text is not changed. They are not among
/// the diagnostics of what is parsed, as any of those leaves it unread.
/// </summary>
internal static class LineEndWarnings
{
    private const string CarriageReturnAndLineFeed = "\r\n";

    /// <param name="filePath">A <c>.goql</c> or a <c>.goml</c> file.</param>
    /// <param name="text">The whole file.</param>
    /// <param name="isMigration">Whether the body of a <c>sql</c> block is one token, and no text.</param>
    public static IEnumerable<DiagnosticInfo> Of(string filePath, string text, bool isMigration)
    {
        if (!text.Contains(CarriageReturnAndLineFeed))
        {
            return [];
        }

        return Lexer
            .Tokenize(text, readsSqlBodies: isMigration)
            .Where(x => x.Kind == TokenKind.String && x.Text.Contains(CarriageReturnAndLineFeed))
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.CarriageReturnInText,
                TokenLocation.Of(filePath, x),
                new EquatableArray<string>([Path.GetExtension(filePath)])
            ));
    }
}
