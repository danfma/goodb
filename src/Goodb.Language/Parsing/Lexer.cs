using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Token kinds produced by the GoodbQL <see cref="Lexer"/>.</summary>
internal enum TokenKind
{
    Identifier,
    Parameter,
    Number,
    LeftBracket,
    RightBracket,

    /// <summary>Digits that C# cannot read as a number, such as <c>5.</c>.</summary>
    MalformedNumber,

    /// <summary>A number with an exponent, such as <c>1.5e-3</c>, which a constraint takes and a unit does not.</summary>
    ExponentNumber,
    String,

    /// <summary>What stands between the braces of a <c>sql</c> block of a migration, whole (031).</summary>
    SqlBody,
    Colon,
    Assign,
    DoubleColon,
    Semicolon,
    LeftBrace,
    RightBrace,
    LeftAngle,
    RightAngle,
    LessEqual,
    GreaterEqual,
    Equals,
    EqualEqual,
    BangEqual,
    AmpAmp,
    PipePipe,
    Amp,
    Pipe,
    Tilde,
    Bang,
    LeftParen,
    RightParen,
    Dot,
    Comma,
    Arrow,
    Question,
    QuestionQuestion,
    QuestionQuestionEquals,
    QuestionDot,
    FatArrow,
    Plus,
    Minus,
    Star,
    Slash,
    Percent,
    PlusEquals,
    MinusEquals,
    EndOfFile,
    Unknown,

    /// <summary>Where a completion is asked for; the lexer reads none.</summary>
    Cursor,
}

/// <summary>A lexical token with its source position (zero-based line/column).</summary>
internal readonly record struct Token(
    TokenKind Kind,
    string Text,
    int Start,
    int Length,
    int Line,
    int Column
)
{
    /// <summary>Where the token ends, when that is on another line than it starts, as of a text of several.</summary>
    public LinePosition? EndOnAnotherLine { get; init; }

    /// <summary>Zero-based line on which the token ends.</summary>
    public int EndLine => EndOnAnotherLine?.Line ?? Line;

    /// <summary>Zero-based column immediately after the token.</summary>
    public int EndColumn => EndOnAnotherLine?.Character ?? Column + Length;

    /// <summary>Character offset immediately after the token.</summary>
    public int End => Start + Length;

    /// <summary>
    /// Whether the token stands where a number of a schema does, with an exponent or not. A malformed one is reported
    /// by the parser of units, for a schema, and by the parser of migrations, and read as a number so that it has no
    /// other consequence.
    /// </summary>
    public bool IsNumber =>
        Kind is TokenKind.Number or TokenKind.MalformedNumber or TokenKind.ExponentNumber;

    /// <summary>What is wrong with a <see cref="TokenKind.MalformedNumber"/>.</summary>
    public string NotANumber =>
        $"'{Text}' is not a number; write the digits 0 to 9, with at least one after a point, such as 5 or 5.0";
}

/// <summary>
/// Hand-written GoodbQL lexer. Recognizes identifiers, punctuation (<c>: ; { } -> ?</c>), skips
/// whitespace and comments (<c>#</c> and <c>//</c> to the end of the line, <c>/* */</c>), and tracks positions for located
/// diagnostics (research §5).
/// </summary>
internal static class Lexer
{
    public const string UnclosedComment = "this comment is not closed; end it with '*/'";

    /// <inheritdoc cref="Tokenize(string, out Token?, bool, List{SilentSpan}?)"/>
    public static List<Token> Tokenize(string text, bool readsSqlBodies = false) =>
        Tokenize(text, out _, readsSqlBodies);

    /// <param name="text">The whole file.</param>
    /// <param name="unclosedComment">
    /// The <c>/*</c> of a comment that is not closed, which takes the rest of the text; otherwise <see langword="null"/>.
    /// </param>
    /// <param name="readsSqlBodies">
    /// Whether it is a migration, where the body of a <c>sql</c> block is not GoodbQL and becomes one token.
    /// </param>
    /// <param name="silent">Where the comments and the string that never ends are added, for what needs to know.</param>
    public static List<Token> Tokenize(
        string text,
        out Token? unclosedComment,
        bool readsSqlBodies = false,
        List<SilentSpan>? silent = null
    )
    {
        unclosedComment = null;
        var tokens = new List<Token>();
        var i = 0;
        var line = 0;
        var column = 0;

        void Advance(int n = 1)
        {
            for (var k = 0; k < n; k++)
            {
                if (EndsLine(text, i))
                {
                    line++;
                    column = 0;
                }
                else
                {
                    column++;
                }

                i++;
            }
        }

        LinePosition? EndAfter(int firstLine) =>
            line == firstLine ? null : new LinePosition(line, column);

        while (i < text.Length)
        {
            var c = text[i];

            if (c is ' ' or '\t' || CSharpLexicalRules.IsNewLine(c))
            {
                Advance();
                continue;
            }

            // A comment ends with its line. A text is read as a whole, so neither mark begins one inside it.
            if (c == '#' || (c == '/' && i + 1 < text.Length && text[i + 1] == '/'))
            {
                var comment = i;

                while (i < text.Length && !CSharpLexicalRules.IsNewLine(text[i]))
                {
                    Advance();
                }

                silent?.Add(new SilentSpan(comment, i, IsOpen: true));

                continue;
            }

            var startLine = line;
            var startColumn = column;
            var start = i;

            // It does not nest, and it may span lines.
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);

                if (close < 0)
                {
                    unclosedComment = new Token(
                        TokenKind.Unknown,
                        "/*",
                        start,
                        2,
                        startLine,
                        startColumn
                    );
                }

                Advance((close < 0 ? text.Length : close + 2) - i);
                silent?.Add(new SilentSpan(start, i, IsOpen: close < 0));

                continue;
            }

            switch (c)
            {
                case ':' when i + 1 < text.Length && text[i + 1] == '=':
                    Advance(2);
                    tokens.Add(new Token(TokenKind.Assign, ":=", start, 2, startLine, startColumn));
                    continue;
                case ':' when i + 1 < text.Length && text[i + 1] == ':':
                    Advance(2);
                    tokens.Add(
                        new Token(TokenKind.DoubleColon, "::", start, 2, startLine, startColumn)
                    );
                    continue;
                case ':':
                    Advance();
                    tokens.Add(new Token(TokenKind.Colon, ":", start, 1, startLine, startColumn));
                    continue;
                case ';':
                    Advance();
                    tokens.Add(
                        new Token(TokenKind.Semicolon, ";", start, 1, startLine, startColumn)
                    );
                    continue;
                case '[':
                    Advance();

                    tokens.Add(
                        new Token(TokenKind.LeftBracket, "[", start, 1, startLine, startColumn)
                    );

                    continue;
                case ']':
                    Advance();

                    tokens.Add(
                        new Token(TokenKind.RightBracket, "]", start, 1, startLine, startColumn)
                    );

                    continue;
                case '{':
                    var dialects = readsSqlBodies ? SqlBlockHeader.DialectsBefore(tokens) : null;
                    Advance();
                    tokens.Add(
                        new Token(TokenKind.LeftBrace, "{", start, 1, startLine, startColumn)
                    );

                    if (dialects is { } named)
                    {
                        var end =
                            SqlBlockScanner.FindEnd(text, start, named).CloseBrace ?? text.Length;

                        var body = text.Substring(i, end - i);

                        var at = new Token(TokenKind.SqlBody, body, i, body.Length, line, column);

                        Advance(body.Length);
                        tokens.Add(at with { EndOnAnotherLine = EndAfter(at.Line) });
                    }

                    continue;
                case '}':
                    Advance();
                    tokens.Add(
                        new Token(TokenKind.RightBrace, "}", start, 1, startLine, startColumn)
                    );
                    continue;
                case '?' when i + 2 < text.Length && text[i + 1] == '?' && text[i + 2] == '=':
                    Advance(3);

                    tokens.Add(
                        new Token(
                            TokenKind.QuestionQuestionEquals,
                            "??=",
                            start,
                            3,
                            startLine,
                            startColumn
                        )
                    );

                    continue;
                case '?' when i + 1 < text.Length && text[i + 1] == '?':
                    Advance(2);
                    tokens.Add(
                        new Token(
                            TokenKind.QuestionQuestion,
                            "??",
                            start,
                            2,
                            startLine,
                            startColumn
                        )
                    );

                    continue;
                // Only before a name: 'a ?.5 : 1' is not written with it.
                case '?'
                    when i + 2 < text.Length
                        && text[i + 1] == '.'
                        && (char.IsLetter(text[i + 2]) || text[i + 2] == '_'):
                    Advance(2);
                    tokens.Add(
                        new Token(TokenKind.QuestionDot, "?.", start, 2, startLine, startColumn)
                    );
                    continue;
                case '?':
                    Advance();
                    tokens.Add(
                        new Token(TokenKind.Question, "?", start, 1, startLine, startColumn)
                    );
                    continue;
                case '<' when i + 1 < text.Length && text[i + 1] == '=':
                    Advance(2);
                    tokens.Add(
                        new Token(TokenKind.LessEqual, "<=", start, 2, startLine, startColumn)
                    );
                    continue;
                case '<':
                    Advance();
                    tokens.Add(
                        new Token(TokenKind.LeftAngle, "<", start, 1, startLine, startColumn)
                    );
                    continue;
                case '>' when i + 1 < text.Length && text[i + 1] == '=':
                    Advance(2);
                    tokens.Add(
                        new Token(TokenKind.GreaterEqual, ">=", start, 2, startLine, startColumn)
                    );
                    continue;
                case '>':
                    Advance();
                    tokens.Add(
                        new Token(TokenKind.RightAngle, ">", start, 1, startLine, startColumn)
                    );
                    continue;
                case '=' when i + 1 < text.Length && text[i + 1] == '>':
                    Advance(2);
                    tokens.Add(
                        new Token(TokenKind.FatArrow, "=>", start, 2, startLine, startColumn)
                    );
                    continue;
                case '=' when i + 1 < text.Length && text[i + 1] == '=':
                    Advance(2);
                    tokens.Add(
                        new Token(TokenKind.EqualEqual, "==", start, 2, startLine, startColumn)
                    );
                    continue;
                case '=':
                    Advance();
                    tokens.Add(new Token(TokenKind.Equals, "=", start, 1, startLine, startColumn));
                    continue;
                case '!' when i + 1 < text.Length && text[i + 1] == '=':
                    Advance(2);
                    tokens.Add(
                        new Token(TokenKind.BangEqual, "!=", start, 2, startLine, startColumn)
                    );
                    continue;
                case '!':
                    Advance();
                    tokens.Add(new Token(TokenKind.Bang, "!", start, 1, startLine, startColumn));
                    continue;
                case '&' when i + 1 < text.Length && text[i + 1] == '&':
                    Advance(2);
                    tokens.Add(new Token(TokenKind.AmpAmp, "&&", start, 2, startLine, startColumn));
                    continue;
                case '|' when i + 1 < text.Length && text[i + 1] == '|':
                    Advance(2);
                    tokens.Add(
                        new Token(TokenKind.PipePipe, "||", start, 2, startLine, startColumn)
                    );
                    continue;
                case '&' or '|' or '~':
                    Advance();

                    var bitwise = c switch
                    {
                        '&' => TokenKind.Amp,
                        '|' => TokenKind.Pipe,
                        _ => TokenKind.Tilde,
                    };

                    tokens.Add(new Token(bitwise, c.ToString(), start, 1, startLine, startColumn));
                    continue;
                case '(':
                    Advance();
                    tokens.Add(
                        new Token(TokenKind.LeftParen, "(", start, 1, startLine, startColumn)
                    );
                    continue;
                case ')':
                    Advance();
                    tokens.Add(
                        new Token(TokenKind.RightParen, ")", start, 1, startLine, startColumn)
                    );
                    continue;
                case ',':
                    Advance();
                    tokens.Add(new Token(TokenKind.Comma, ",", start, 1, startLine, startColumn));
                    continue;
                case '-' when i + 1 < text.Length && text[i + 1] == '>':
                    Advance(2);
                    tokens.Add(new Token(TokenKind.Arrow, "->", start, 2, startLine, startColumn));
                    continue;
                case '+' or '-' when i + 1 < text.Length && text[i + 1] == '=':
                    Advance(2);
                    tokens.Add(
                        new Token(
                            c == '+' ? TokenKind.PlusEquals : TokenKind.MinusEquals,
                            text.Substring(start, 2),
                            start,
                            2,
                            startLine,
                            startColumn
                        )
                    );

                    continue;
                case '+' or '-' or '*' or '/' or '%':
                    Advance();

                    var arithmetic = c switch
                    {
                        '+' => TokenKind.Plus,
                        '-' => TokenKind.Minus,
                        '*' => TokenKind.Star,
                        '/' => TokenKind.Slash,
                        _ => TokenKind.Percent,
                    };

                    tokens.Add(
                        new Token(arithmetic, c.ToString(), start, 1, startLine, startColumn)
                    );

                    continue;
                case '.' when !(i + 1 < text.Length && char.IsDigit(text[i + 1])):
                    Advance();
                    tokens.Add(new Token(TokenKind.Dot, ".", start, 1, startLine, startColumn));
                    continue;
            }

            if (c == '"')
            {
                Advance(); // opening quote
                var contentStart = i;

                while (i < text.Length && text[i] != '"')
                {
                    // An escape is two characters, so an escaped quote does not end the literal.
                    Advance(text[i] == '\\' && i + 1 < text.Length ? 2 : 1);
                }

                var contentLen = i - contentStart;
                if (i < text.Length)
                {
                    Advance(); // closing quote
                }
                else
                {
                    silent?.Add(new SilentSpan(start, i, IsOpen: true));
                }

                tokens.Add(
                    new Token(
                        TokenKind.String,
                        text.Substring(contentStart, contentLen),
                        start,
                        i - start,
                        startLine,
                        startColumn
                    )
                    {
                        EndOnAnotherLine = EndAfter(startLine),
                    }
                );
                continue;
            }

            if (char.IsDigit(c) || (c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
            {
                var seenDot = false;
                while (i < text.Length && (char.IsDigit(text[i]) || (text[i] == '.' && !seenDot)))
                {
                    if (text[i] == '.')
                    {
                        seenDot = true;
                    }

                    Advance();
                }

                var digits = text.Substring(start, i - start);
                var exponentLength = IsWellFormed(digits) ? ExponentLength(text, i) : 0;
                var kind = NumberKind(digits, exponentLength);
                Advance(exponentLength);

                var numLen = i - start;
                var number = text.Substring(start, numLen);
                tokens.Add(new Token(kind, number, start, numLen, startLine, startColumn));
                continue;
            }

            // '@name' is one token whose text is the bare name; its span keeps the prefix.
            if (c == '@' && i + 1 < text.Length && IsIdentifierStart(text[i + 1]))
            {
                Advance();

                while (i < text.Length && IsIdentifierPart(text[i]))
                {
                    Advance();
                }

                tokens.Add(
                    new Token(
                        TokenKind.Parameter,
                        text.Substring(start + 1, i - start - 1),
                        start,
                        i - start,
                        startLine,
                        startColumn
                    )
                );

                continue;
            }

            if (IsIdentifierStart(c))
            {
                while (i < text.Length && IsIdentifierPart(text[i]))
                {
                    Advance();
                }

                var len = i - start;
                tokens.Add(
                    new Token(
                        TokenKind.Identifier,
                        text.Substring(start, len),
                        start,
                        len,
                        startLine,
                        startColumn
                    )
                );
                continue;
            }

            Advance();
            tokens.Add(
                new Token(TokenKind.Unknown, c.ToString(), start, 1, startLine, startColumn)
            );
        }

        tokens.Add(new Token(TokenKind.EndOfFile, string.Empty, i, 0, line, column));
        return tokens;
    }

    // The lines are those of C#, where "\r\n" is one end, so that a diagnostic is where an editor shows it.
    internal static bool EndsLine(string text, int at) =>
        CSharpLexicalRules.IsNewLine(text[at])
        && !(text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n');

    private static TokenKind NumberKind(string digits, int exponentLength)
    {
        if (!IsWellFormed(digits))
        {
            return TokenKind.MalformedNumber;
        }

        return exponentLength > 0 ? TokenKind.ExponentNumber : TokenKind.Number;
    }

    // How long the exponent that starts at `start` is: an e, a sign or none, and one digit at least. 0 when there is
    // none.
    private static int ExponentLength(string text, int start)
    {
        var digits = start + 1;

        if (start >= text.Length || text[start] is not ('e' or 'E'))
        {
            return 0;
        }

        if (digits < text.Length && text[digits] is '+' or '-')
        {
            digits++;
        }

        var end = digits;

        while (end < text.Length && text[end] is >= '0' and <= '9')
        {
            end++;
        }

        return end > digits ? end - start : 0;
    }

    // C# reads the digits 0 to 9 alone, and wants one after the point.
    private static bool IsWellFormed(string number) =>
        number[number.Length - 1] != '.' && number.All(x => x == '.' || x is >= '0' and <= '9');

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
