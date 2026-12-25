using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What is wrong with the text of a file itself, whatever it declares.</summary>
internal static class LexicalProblems
{
    public static IEnumerable<DiagnosticInfo> Of(string filePath, string text)
    {
        var tokens = Lexer.Tokenize(text, out var unclosedComment);

        var unclosed = unclosedComment is { } opening
            ? new[] { Report(filePath, opening, "this comment is not closed; end it with '*/'") }
            : [];

        return unclosed.Concat(
            tokens
                .Where(x => x.Kind == TokenKind.MalformedNumber)
                .Select(x =>
                    Report(
                        filePath,
                        x,
                        $"'{x.Text}' is not a number; write the digits 0 to 9, with at least one after a point, such as 5 or 5.0"
                    )
                )
        );
    }

    private static DiagnosticInfo Report(string filePath, Token token, string message) =>
        new(
            DiagnosticDescriptors.SyntaxError,
            TokenLocation.Of(filePath, token),
            new EquatableArray<string>([message])
        );
}
