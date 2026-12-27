using System.Collections.Generic;
using System.IO;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Warns of a text of a file that has a carriage return written in it (<c>ORM530</c>): the text keeps the line ends of
/// the file, which Git may change when it checks the file out. The value of the text is not changed. They are not among
/// the diagnostics of what is parsed, as any of those leaves it unread.
/// </summary>
internal static class LineEndWarnings
{
    /// <param name="filePath">A <c>.goql</c> or a <c>.goml</c> file.</param>
    /// <param name="text">The whole file.</param>
    public static IEnumerable<DiagnosticInfo> Of(string filePath, string text)
    {
        if (!text.Contains('\r'))
        {
            return [];
        }

        var isMigration = MigrationDirectoryFile.IsMigrationOfEitherExtension(filePath);

        return Lexer
            .Tokenize(text, readsSqlBodies: isMigration)
            .Where(x => x.Kind == TokenKind.String && x.Text.Contains('\r'))
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.CarriageReturnInText,
                TokenLocation.Of(filePath, x),
                new EquatableArray<string>([Path.GetExtension(filePath)])
            ));
    }
}
