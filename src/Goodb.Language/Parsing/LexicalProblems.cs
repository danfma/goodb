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

        return Of(filePath, tokens, unclosedComment);
    }

    /// <summary>The same, for one that has read the tokens.</summary>
    public static IEnumerable<DiagnosticInfo> Of(
        string filePath,
        IReadOnlyList<Token> tokens,
        Token? unclosedComment
    )
    {
        var unclosed = unclosedComment is { } opening
            ? new[] { Report(filePath, opening, Lexer.UnclosedComment) }
            : [];

        return unclosed.Concat(
            tokens
                .Where(x => x.Kind == TokenKind.MalformedNumber)
                .Select(x => Report(filePath, x, x.NotANumber))
        );
    }

    private static DiagnosticInfo Report(string filePath, Token token, string message) =>
        new(
            DiagnosticDescriptors.SyntaxError,
            TokenLocation.Of(filePath, token),
            new EquatableArray<string>([message])
        );
}
