using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The tokens of one file, the place reached in them, and what is wrong with them.</summary>
internal sealed class TokenStream
{
    private readonly string _filePath;
    private readonly string _text;
    private readonly List<Token> _tokens;
    private readonly List<DiagnosticInfo> _diagnostics;
    private readonly Token? _unclosedComment;
    private readonly Dictionary<int, int> _closingParentheses = [];
    private int _pos;
    private int _matchedFrom;
    private int _matchedTo;

    public TokenStream(
        string filePath,
        string text,
        List<DiagnosticInfo> diagnostics,
        bool readsSqlBodies = false,
        AskedCursor? cursor = null
    )
    {
        _filePath = filePath;
        _text = text;
        Asked = cursor;

        _tokens = cursor is null
            ? Lexer.Tokenize(text, out _unclosedComment, readsSqlBodies)
            : AskedTokens.Of(text, out _unclosedComment, cursor);

        _diagnostics = diagnostics;
    }

    /// <summary>Reads on from a place in tokens that another parser holds, without the text they come from.</summary>
    public TokenStream(
        string filePath,
        List<Token> tokens,
        int position,
        List<DiagnosticInfo> diagnostics
    )
    {
        _filePath = filePath;
        _text = string.Empty;
        _tokens = tokens;
        _diagnostics = diagnostics;
        _pos = position;
    }

    public string FilePath => _filePath;

    /// <summary>The declarations that an <c>ORM105</c> writes anew, to be held to what else is wrong with them.</summary>
    public List<RemovedFormSuggestion> Suggestions { get; } = [];

    /// <summary>What is told of the names that are read, if anything is.</summary>
    public ParserNames? Said { get; init; }

    /// <summary>Where a completion is asked for, if one is.</summary>
    public AskedCursor? Asked { get; }

    public bool IsAtCursor => Current.Kind == TokenKind.Cursor;

    /// <summary>Whether the cursor stands between <paramref name="position"/> and the place reached.</summary>
    public bool HasCursorSince(int position)
    {
        if (Asked is null)
        {
            return false;
        }

        // Where the parentheses were not closed, the cursor may be the token that stopped the reading.
        var last = Previous.Kind
            is TokenKind.LeftParen
                or TokenKind.Comma
                or TokenKind.Colon
                or TokenKind.DoubleColon
            ? _pos
            : _pos - 1;

        for (var i = position; i <= last; i++)
        {
            if (_tokens[i].Kind == TokenKind.Cursor)
            {
                return true;
            }
        }

        return false;
    }

    public int Position => _pos;

    /// <summary>The tokens, for a parser that reads a part of them by rules of its own.</summary>
    public IReadOnlyList<Token> Tokens => _tokens;

    /// <summary>Goes on from where such a parser stopped.</summary>
    public void MoveTo(int position) => _pos = System.Math.Min(position, _tokens.Count - 1);

    public Token Current => _tokens[_pos];

    public Token Peek => _tokens[System.Math.Min(_pos + 1, _tokens.Count - 1)];

    /// <summary>The token <paramref name="offset"/> ahead, or the last one.</summary>
    public Token PeekAt(int offset) => _tokens[System.Math.Min(_pos + offset, _tokens.Count - 1)];

    public Token Previous => _tokens[System.Math.Max(_pos - 1, 0)];

    /// <summary>The text from the start of <paramref name="first"/> to the end of the last token read.</summary>
    public TextSpan SpanFrom(int first) =>
        TextSpan.FromBounds(first, System.Math.Max(first, Previous.Start + Previous.Length));

    public bool IsAtEnd => Current.Kind == TokenKind.EndOfFile;

    /// <summary>The place of the first token that passes of those read from <paramref name="start"/>; null for none.</summary>
    public int? FirstReadSince(int start, System.Predicate<Token> passes)
    {
        var found = _tokens.FindIndex(start, _pos - start, passes);

        return found < 0 ? null : found;
    }

    public bool IsKeyword(string keyword) =>
        Current.Kind == TokenKind.Identifier && Current.Text == keyword;

    public Token Advance()
    {
        var token = Current;

        if (_pos < _tokens.Count - 1)
        {
            _pos++;
        }

        return token;
    }

    /// <summary>
    /// The name of a type at the current token, with the module written in front of it (049), as one token that covers
    /// both.
    /// </summary>
    public Token PeekTypeName()
    {
        if (Peek.Kind != TokenKind.Dot || PeekAt(2).Kind != TokenKind.Identifier)
        {
            return Current;
        }

        var name = PeekAt(2);

        return Current with
        {
            Text = Current.Text + "." + name.Text,
            Length = name.Start + name.Length - Current.Start,
        };
    }

    /// <summary>Reads what <see cref="PeekTypeName"/> says.</summary>
    public Token AdvanceTypeName()
    {
        var written = PeekTypeName();

        if (written.Length > Current.Length)
        {
            Advance(); // the module
            Advance(); // '.'
        }

        Advance();

        return written;
    }

    public bool Accept(TokenKind kind)
    {
        if (Current.Kind != kind)
        {
            return false;
        }

        Advance();

        return true;
    }

    public bool Expect(TokenKind kind, string what)
    {
        if (Accept(kind))
        {
            return true;
        }

        Error($"expected {what} but found '{Describe(Current)}'");

        return false;
    }

    /// <summary>Says that what <paramref name="name"/> names is declared from <paramref name="first"/> to here.</summary>
    public void Covered(Token name, Token first, Token? last = null) =>
        Said?.Covers(name, first, last ?? Previous);

    /// <summary>The source text from the start of <paramref name="first"/> to the end of the last token read.</summary>
    public string TextFrom(Token first) =>
        Previous.Start < first.Start || _text.Length == 0
            ? string.Empty
            : _text.Substring(first.Start, Previous.Start + Previous.Length - first.Start);

    /// <summary>Skips past the next <c>;</c>, or up to the <c>}</c> that closes what holds it.</summary>
    public void SkipStatement()
    {
        while (
            Current.Kind is not (TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.EndOfFile)
        )
        {
            Advance();
        }

        Accept(TokenKind.Semicolon);
    }

    /// <summary>Whether an annotation is here, or a word that begins a declaration with the name that follows it.</summary>
    public bool StartsDeclaration() =>
        Current.Kind == TokenKind.Parameter
        || (
            Current.Kind == TokenKind.Identifier
            && Peek.Kind == TokenKind.Identifier
            && Current.Text
                is "entity"
                    or "abstract"
                    or "external"
                    or "scalar"
                    or "trait"
                    or "alias"
                    or "function"
                    or "session"
                    or "record"
                    or "query"
                    or "mutation"
                    or "group"
        );

    /// <summary>
    /// Skips what is left of a statement that is not finished, as <see cref="SkipStatement"/> does, but takes nothing of
    /// a declaration that follows it.
    /// </summary>
    public void SkipUnfinished()
    {
        while (
            Current.Kind is not (TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.EndOfFile)
            && !StartsDeclaration()
        )
        {
            Advance();
        }

        Accept(TokenKind.Semicolon);
    }

    /// <summary>The expression of a check, or <see langword="null"/> after reporting why there is none.</summary>
    /// <param name="checkedBy">The annotation that holds it, as a refusal names it.</param>
    /// <param name="readsSession">Whether the condition may read a value of the session.</param>
    /// <param name="readsNow">Whether 'std::now()' is read, for what refuses it by saying why (061, 063).</param>
    public Expression? ReadCheck(
        string checkedBy = "'@check'",
        bool readsSession = false,
        bool readsNow = false
    )
    {
        var parser = new ExpressionParser(
            _filePath,
            _tokens,
            _pos,
            _diagnostics,
            TextLiteral.DecodeSchema,
            [],
            inCheck: true,
            said: Said,
            checkedBy: checkedBy,
            cursor: Asked,
            conditionReadsSession: readsSession,
            readsNow: readsNow
        );

        var expression = parser.Parse();
        _pos = parser.Position;

        return expression;
    }

    /// <summary>
    /// The GoodbQL of a check that is written in quotes (061), read as if it stood in the file, so that what is wrong
    /// with it is said at its place; <see langword="null"/> after reporting why there is none.
    /// </summary>
    /// <param name="text">The text token.</param>
    /// <param name="checkedBy">The annotation that holds it, as a refusal names it.</param>
    /// <param name="note">What is added to each refusal of it.</param>
    public Expression? ReadCheckInText(Token text, string checkedBy, string? note)
    {
        var found = _diagnostics.Count;
        var tokens = EmbeddedTokens.Of(text, out var unclosedComment);
        _diagnostics.AddRange(LexicalProblems.Of(_filePath, tokens, unclosedComment));

        var parser = new ExpressionParser(
            _filePath,
            tokens,
            0,
            _diagnostics,
            TextLiteral.DecodeSchema,
            [],
            inCheck: true,
            said: Said,
            checkedBy: checkedBy,
            readsNow: true
        );

        var expression = parser.Parse();
        var rest = tokens[System.Math.Min(parser.Position, tokens.Count - 1)];

        if (expression is not null && rest.Kind != TokenKind.EndOfFile)
        {
            Report(
                DiagnosticDescriptors.SyntaxError,
                LocationOf(rest),
                $"expected the end of the condition but found '{Describe(rest)}'"
            );

            expression = null;
        }

        if (note is not null)
        {
            for (var i = found; i < _diagnostics.Count; i++)
            {
                _diagnostics[i] = _diagnostics[i] with { Note = note };
            }
        }

        return expression;
    }

    /// <summary>
    /// Skips past the <c>)</c> that closes the parenthesis whose content starts at <paramref name="content"/>. Nothing
    /// moves when the declaration or the body ends before one.
    /// </summary>
    public void SkipPastClosingParenthesis(int content)
    {
        // The content starts right after its '('.
        var opening = content - 1;

        if (opening < _matchedFrom || opening >= _matchedTo)
        {
            MatchParentheses(opening);
        }

        if (_closingParentheses.TryGetValue(opening, out var closing))
        {
            _pos = closing;
            Advance();
        }
    }

    /// <summary>Reports what is wrong with the text itself, for a parser that reads the whole of it.</summary>
    public void ReportMalformedTokens() =>
        _diagnostics.AddRange(LexicalProblems.Of(_filePath, _tokens, _unclosedComment));

    public LocationInfo LocationOf(Token token) => TokenLocation.Of(_filePath, token);

    public LocationInfo LocationBetween(Token first, Token last) =>
        TokenLocation.Between(_filePath, first, last);

    public void Error(string message) =>
        Report(DiagnosticDescriptors.SyntaxError, LocationOf(Current), message);

    public void Report(DiagnosticInfo problem) => _diagnostics.Add(problem);

    public void Report(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) =>
        _diagnostics.Add(
            new DiagnosticInfo(descriptor, location, new EquatableArray<string>(args))
        );

    public static string Describe(Token token) =>
        token.Kind == TokenKind.EndOfFile ? "end of file" : token.Text;

    // Where each '(' is closed, from `start` to where the declaration or body ends. A stretch is read once: a file of
    // many that never close would otherwise be read to the end of the stretch for each of them.
    private void MatchParentheses(int start)
    {
        var open = new Stack<int>();
        var at = start;
        _closingParentheses.Clear();

        for (; at < _tokens.Count && !EndsStretch(_tokens[at].Kind); at++)
        {
            if (_tokens[at].Kind == TokenKind.LeftParen)
            {
                open.Push(at);
            }
            else if (_tokens[at].Kind == TokenKind.RightParen && open.Count > 0)
            {
                _closingParentheses[open.Pop()] = at;
            }
        }

        _matchedFrom = start;
        _matchedTo = at;
    }

    private static bool EndsStretch(TokenKind kind) =>
        kind
            is TokenKind.Semicolon
                or TokenKind.LeftBrace
                or TokenKind.RightBrace
                or TokenKind.EndOfFile;
}
