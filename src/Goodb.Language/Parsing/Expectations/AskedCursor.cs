using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Expectations;

/// <summary>Expectations captured while reading an annotation before its target declaration is known.</summary>
internal sealed record CapturedExpectations(IReadOnlyList<Expectation> Expected, bool IsClosed);

/// <summary>
/// The place where something is asked of a parser: the word being written there, or the empty place, becomes one token of
/// its own, and the parser that reaches it says what it expects. A build never has one.
/// </summary>
/// <param name="offset">The offset in the text.</param>
internal sealed class AskedCursor(int offset)
{
    private readonly List<Expectation> _expected = [];
    private bool _isClosed;
    private List<Expectation>? _captured;
    private bool _capturedClosed;

    /// <summary>What the parsers that reached the cursor said, in the order said.</summary>
    public IReadOnlyList<Expectation> Expected => _expected;

    /// <summary>Whether a parser has failed at the cursor, after which nothing more is expected there.</summary>
    public bool IsClosed => _isClosed;

    /// <summary>Where the word that is written starts, and how long it is.</summary>
    public (int Start, int Length) Word { get; private set; }

    /// <summary>The names in scope where the parser stands, as the parser that set it sees them.</summary>
    public System.Func<CursorScope>? Scope { get; set; }

    public CursorScope CurrentScope => Scope?.Invoke() ?? CursorScope.Empty;

    /// <summary>Something that may stand at the cursor, while more may.</summary>
    public void Expects(Expectation expectation)
    {
        if (_captured is not null)
        {
            if (!_capturedClosed)
            {
                _captured.Add(expectation);
            }

            return;
        }

        if (!_isClosed)
        {
            _expected.Add(expectation);
        }
    }

    /// <summary>What may stand at the cursor, of a parser that takes nothing of the text past it.</summary>
    public void Takes(Expectation expectation)
    {
        Expects(expectation);

        if (_captured is not null)
        {
            _capturedClosed = true;
        }
        else
        {
            _isClosed = true;
        }
    }

    /// <summary>Begins buffering expectations into a separate list until <see cref="EndCapture"/> is called.</summary>
    public void StartCapture()
    {
        _captured = [];
        _capturedClosed = false;
    }

    /// <summary>Stops buffering expectations and returns what was recorded, or <see langword="null"/> if nothing was.</summary>
    public CapturedExpectations? EndCapture()
    {
        if (_captured is not { } captured)
        {
            return null;
        }

        var result =
            captured.Count == 0 && !_capturedClosed
                ? null
                : new CapturedExpectations(captured, _capturedClosed);

        _captured = null;
        _capturedClosed = false;

        return result;
    }

    /// <summary>Publishes previously captured expectations once the enclosing declaration target is known.</summary>
    public void Replay(CapturedExpectations? captured)
    {
        if (captured is null || _isClosed)
        {
            return;
        }

        _expected.AddRange(captured.Expected);

        if (captured.IsClosed)
        {
            _isClosed = true;
        }
    }

    /// <summary>A parser that starts over the same text as another one asks again.</summary>
    public void Reopen() => _isClosed = false;

    /// <summary>
    /// Puts the token of the cursor into the tokens of the text, unless the cursor stands in a comment, a string or a
    /// number, where nothing is expected.
    /// </summary>
    public void Place(string text, List<Token> tokens, IReadOnlyList<SilentSpan> silent)
    {
        foreach (var span in silent)
        {
            if (span.Holds(offset))
            {
                return;
            }
        }

        var index = 0;

        while (tokens[index].Kind != TokenKind.EndOfFile && End(tokens[index]) < offset)
        {
            index++;
        }

        // What ends here and is no word, such as '.', stands before the cursor.
        if (
            tokens[index].Kind != TokenKind.EndOfFile
            && End(tokens[index]) == offset
            && !IsWord(tokens[index])
        )
        {
            index++;
        }

        if (JoinConditionalDot(tokens, index))
        {
            index--;
        }

        var token = tokens[index];
        var touches = token.Kind != TokenKind.EndOfFile && token.Start < offset;

        if (token.Kind == TokenKind.Identifier && token.Start <= offset)
        {
            Replace(tokens, index, token, string.Empty, token.Start, token.Length);
        }
        else if (token.Kind == TokenKind.Parameter && touches)
        {
            Replace(tokens, index, token, "@", token.Start + 1, token.Length - 1);
        }
        else if (token is { Kind: TokenKind.Unknown, Text: "@" } && touches)
        {
            Replace(tokens, index, token, "@", offset, 0);
        }
        else if (!touches)
        {
            Word = (offset, 0);
            tokens.Insert(index, TokenAt(text, offset));
        }
    }

    // '?.' is one token only before a name, and the name is what is not written yet.
    private static bool JoinConditionalDot(List<Token> tokens, int index)
    {
        if (
            index < 2
            || tokens[index - 1] is not { Kind: TokenKind.Dot } dot
            || tokens[index - 2] is not { Kind: TokenKind.Question } question
            || dot.Start != question.Start + 1
        )
        {
            return false;
        }

        tokens[index - 2] = question with { Kind = TokenKind.QuestionDot, Text = "?.", Length = 2 };
        tokens.RemoveAt(index - 1);

        return true;
    }

    private void Replace(
        List<Token> tokens,
        int index,
        Token written,
        string mark,
        int start,
        int length
    )
    {
        Word = (start, length);
        tokens[index] = written with { Kind = TokenKind.Cursor, Text = mark };
    }

    private static Token TokenAt(string text, int offset)
    {
        var line = 0;
        var column = 0;

        for (var i = 0; i < offset; i++)
        {
            if (Lexer.EndsLine(text, i))
            {
                line++;
                column = 0;
            }
            else
            {
                column++;
            }
        }

        return new Token(TokenKind.Cursor, string.Empty, offset, 0, line, column);
    }

    private static bool IsWord(Token token) =>
        token.Kind is TokenKind.Identifier or TokenKind.Parameter
        || token is { Kind: TokenKind.Unknown, Text: "@" }
        || token.IsNumber;

    private static int End(Token token) => token.Start + token.Length;
}

/// <summary>A part of the text where nothing is expected: a comment, or a string that never ends.</summary>
/// <param name="Start">Where it starts.</param>
/// <param name="End">The offset after it.</param>
/// <param name="IsOpen">Whether what is written at its end is still of it, as after <c>//</c>.</param>
internal readonly record struct SilentSpan(int Start, int End, bool IsOpen)
{
    public bool Holds(int offset) => offset > Start && (offset < End || (IsOpen && offset == End));
}
