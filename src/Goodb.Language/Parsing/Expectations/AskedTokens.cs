using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Expectations;

/// <summary>The tokens of a text in which something is asked at a place.</summary>
internal static class AskedTokens
{
    public static List<Token> Of(string text, out Token? unclosedComment, AskedCursor? cursor)
    {
        if (cursor is null)
        {
            return Lexer.Tokenize(text, out unclosedComment);
        }

        var silent = new List<SilentSpan>();
        var tokens = Lexer.Tokenize(text, out unclosedComment, silent: silent);
        cursor.Reopen();
        cursor.Place(text, tokens, silent);

        return tokens;
    }
}
