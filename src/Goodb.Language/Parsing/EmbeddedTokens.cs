using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The tokens of a text that holds GoodbQL (061), each at the place in the file where it was written.</summary>
internal static class EmbeddedTokens
{
    /// <param name="text">A text token: its <see cref="Token.Text"/> is what stands between the quotes.</param>
    /// <param name="unclosedComment">A <c>/*</c> of the text that is not closed, or <see langword="null"/>.</param>
    public static List<Token> Of(Token text, out Token? unclosedComment)
    {
        var places = Places.Of(text);
        var tokens = Lexer.Tokenize(places.Content, out var unclosed);

        unclosedComment = unclosed is { } opening ? places.InFile(opening) : null;

        return [.. tokens.Select(places.InFile)];
    }

    // What the text says, and where in the file each of its characters is.
    private sealed class Places
    {
        private readonly List<(int Start, int Line, int Column)> _places = [];

        private Places(string content) => Content = content;

        public string Content { get; }

        public static Places Of(Token text)
        {
            var written = text.Text;
            var places = new Places(TextLiteral.DecodeSchema(written));
            var line = text.Line;
            var column = text.Column + 1;

            for (var at = 0; at < written.Length; at++)
            {
                // '\"' is the quote: its place is that of the backslash.
                var escaped =
                    written[at] == '\\' && at + 1 < written.Length && written[at + 1] == '"';

                places._places.Add((text.Start + 1 + at, line, column));

                if (escaped)
                {
                    column++;
                    at++;
                }

                if (Lexer.EndsLine(written, at))
                {
                    line++;
                    column = 0;
                }
                else
                {
                    column++;
                }
            }

            // The end of the text, which is where its closing quote is.
            places._places.Add((text.Start + 1 + written.Length, line, column));

            return places;
        }

        public Token InFile(Token token)
        {
            var from = _places[token.Start];

            return token with
            {
                Start = from.Start,
                Length =
                    token.Length == 0 ? 0 : _places[token.Start + token.Length].Start - from.Start,
                Line = from.Line,
                Column = from.Column,
            };
        }
    }
}
