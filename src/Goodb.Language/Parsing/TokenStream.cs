using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The tokens of one file, the place reached in them, and what is wrong with them.</summary>
internal sealed class TokenStream
{
    private readonly string _filePath;
    private readonly string _text;
    private readonly List<Token> _tokens;
    private readonly List<DiagnosticInfo> _diagnostics;
    private readonly bool _isMigration;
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
        _isMigration = readsSqlBodies;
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

    /// <summary>Whether what is read stands inside a <c>rules</c> block, where a rule has no <c>@</c> (085).</summary>
    public bool IsInRulesBlock { get; set; }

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

    /// <summary>
    /// Clears transient diagnostics and suggestions and moves to <paramref name="position"/>, keeping the parenthesis
    /// matching cache intact for reuse across skipped declarations.
    /// </summary>
    public void ResetTo(int position)
    {
        _diagnostics.Clear();
        Suggestions.Clear();
        MoveTo(position);
    }

    public Token Current => _tokens[_pos];

    public Token Peek => _tokens[System.Math.Min(_pos + 1, _tokens.Count - 1)];

    /// <summary>The token <paramref name="offset"/> ahead, or the last one.</summary>
    public Token PeekAt(int offset) => _tokens[System.Math.Min(_pos + offset, _tokens.Count - 1)];

    public Token Previous => _tokens[System.Math.Max(_pos - 1, 0)];

    /// <summary>The text from the start of <paramref name="first"/> to the end of the last token read.</summary>
    public TextSpan SpanFrom(int first) =>
        TextSpan.FromBounds(first, System.Math.Max(first, Previous.Start + Previous.Length));

    public bool IsAtEnd => Current.Kind == TokenKind.EndOfFile;

    /// <summary>Whether <see cref="Current"/> starts on a later line than where <see cref="Previous"/> ended (090).</summary>
    public bool StartsNewLine => _pos > 0 && ItemEnd.IsNewLine(Previous, Current);

    /// <summary>
    /// Ends an item (090): consumes an optional <c>;</c> (including one alone on the next line), accepts a new line,
    /// closing <c>}</c> or end of file, refuses <c>,</c> inside a <c>{ … }</c> block (<c>ORM656</c>), refuses a
    /// following item on the same line without <c>;</c> (<c>ORM655</c>), and skips unexpected trailing tokens on the
    /// same line otherwise.
    /// </summary>
    public bool EndsItem(bool inBlock, System.Func<bool> startsNext)
    {
        if (Current.Kind == TokenKind.Semicolon)
        {
            Advance();

            return true;
        }

        if (Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
        {
            return true;
        }

        if (inBlock && Current.Kind == TokenKind.Comma)
        {
            Report(ItemEnd.Comma(_filePath, Current));
            Advance();

            return true;
        }

        if (StartsNewLine || IsAtCursor)
        {
            return true;
        }

        if (startsNext())
        {
            Report(ItemEnd.MissingSeparator(_filePath, Previous, Current));

            return true;
        }

        Error($"expected ';' or a new line, but found '{Describe(Current)}'");
        SkipRestOfLine();

        return false;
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
    public void Covered(Token name, Token first) => Said?.Covers(name, first, Previous);

    /// <summary>The source text from the start of <paramref name="first"/> to the end of the last token read.</summary>
    public string TextFrom(Token first) =>
        Previous.Start < first.Start || _text.Length == 0
            ? string.Empty
            : _text.Substring(first.Start, Previous.Start + Previous.Length - first.Start);

    /// <summary>Skips what is left of the current line, up to <c>;</c>, <c>}</c>, end of file, or the next line.</summary>
    public void SkipStatement() => SkipRestOfLine();

    /// <summary>
    /// Skips tokens remaining on the line of the last consumed token (or of <see cref="Current"/> when nothing has
    /// been consumed yet), balancing any nested <c>{ … }</c> block opened on that line and stopping at <c>;</c>,
    /// <c>}</c>, end of file, or the next line (090).
    /// </summary>
    public void SkipRestOfLine() => SkipRestOfLine(_pos > 0 ? Previous.EndLine : Current.Line);

    private void SkipRestOfLine(int stopLine)
    {
        var depth = 0;

        while (!IsAtEnd)
        {
            var kind = Current.Kind;

            if (depth == 0 && (kind == TokenKind.RightBrace || Current.Line > stopLine))
            {
                return;
            }

            if (depth == 0 && kind == TokenKind.Semicolon)
            {
                Advance();

                return;
            }

            Advance();

            if (kind == TokenKind.LeftBrace)
            {
                depth++;
            }
            else if (kind == TokenKind.RightBrace && --depth == 0)
            {
                Accept(TokenKind.Semicolon);

                return;
            }
        }
    }

    /// <summary>
    /// Advances past an unexpected token that starts a broken item and skips the rest of its line (090).
    /// </summary>
    public void SkipLine()
    {
        if (Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
        {
            return;
        }

        if (Accept(TokenKind.Semicolon))
        {
            return;
        }

        SkipRestOfLine(Current.Line);
    }

    /// <summary>Whether an annotation is here, or a word that begins a declaration with the name that follows it.</summary>
    public bool StartsDeclaration() =>
        Current.Kind == TokenKind.Parameter || StartsDeclarationWithoutAnnotations();

    /// <summary>Whether a top-level item starts here, for either a <c>.goql</c> schema or a <c>.goml</c> migration.</summary>
    public bool StartsItem() => _isMigration ? StartsMigrationStatement() : StartsDeclaration();

    /// <summary>Whether a top-level <c>.goql</c> declaration keyword starts here (without leading annotations).</summary>
    public bool StartsDeclarationWithoutAnnotations() =>
        StartsDeclarationWithoutAnnotationsAt(_pos);

    /// <summary>
    /// Whether the current token can be read as the name after <c>module</c>, rather than the start of a declaration
    /// following an unfinished <c>module</c> (090).
    /// </summary>
    public bool StartsModuleName() =>
        Current.Kind == TokenKind.Identifier
        && !(
            StartsDeclarationWithoutAnnotations()
            && (StartsNewLine || !ItemEnd.IsNewLine(Current, Peek))
        );

    /// <summary>
    /// Whether the current position begins a top-level declaration (or migration statement when reading a
    /// <c>.goml</c> file), possibly preceded by annotations, for recovering when an enclosing delimiter is missing
    /// (090).
    /// </summary>
    public bool StartsTopLevelDeclarationWithAnnotations() => StartsTopLevelDeclarationAt(_pos);

    /// <summary>
    /// Whether a database-qualified <c>sql { … }</c> statement (such as <c>postgres::sql { … }</c>) starts here
    /// (031, 090).
    /// </summary>
    public bool StartsDatabaseSql() => StartsDatabaseSqlAt(_pos);

    private bool StartsStatementWithoutAnnotationsAt(int index) =>
        _isMigration
            ? StartsMigrationStatementAt(index)
            : StartsDeclarationWithoutAnnotationsAt(index);

    private bool StartsMigrationStatementAt(int index)
    {
        Token At(int offset) => _tokens[System.Math.Min(index + offset, _tokens.Count - 1)];

        var first = At(0);
        var second = At(1);

        if (first.Kind != TokenKind.Identifier || second.Kind == TokenKind.Colon)
        {
            return false;
        }

        if (first.Text == "todo")
        {
            return true;
        }

        if (first.Text is "declare" or "run" or "sql")
        {
            return second.Kind == TokenKind.LeftBrace;
        }

        if (second.Kind == TokenKind.DoubleColon)
        {
            return StartsDatabaseSqlAt(index);
        }

        return first.Text
                is "module"
                    or "create"
                    or "external"
                    or "adopt"
                    or "alter"
                    or "rename"
                    or "keep"
                    or "restore"
                    or "drop"
                    or "insert"
                    or "update"
                    or "delete"
                    or "without"
            && second.Kind is TokenKind.Identifier or TokenKind.Parameter;
    }

    private bool StartsDatabaseSqlAt(int index)
    {
        Token At(int offset) => _tokens[System.Math.Min(index + offset, _tokens.Count - 1)];

        return At(0).Kind == TokenKind.Identifier
            && At(1).Kind == TokenKind.DoubleColon
            && DatabaseName.Named(At(0).Text) is not null
            && At(2) is { Kind: TokenKind.Identifier, Text: SqlBlockHeader.Keyword }
            && At(3).Kind == TokenKind.LeftBrace;
    }

    private bool StartsDeclarationWithoutAnnotationsAt(int index)
    {
        Token At(int offset) => _tokens[System.Math.Min(index + offset, _tokens.Count - 1)];

        var first = At(0);
        var second = At(1);
        var third = At(2);

        return DatabaseExtensions.ExtensionWord.Starts(first, second, third)
            || (
                first.Kind == TokenKind.Identifier
                && second.Kind == TokenKind.Identifier
                && (
                    first.Text
                        is "entity"
                            or "abstract"
                            or "external"
                            or "scalar"
                            or "trait"
                            or "alias"
                            or "function"
                            or "session"
                            or "record"
                            or "struct"
                            or "query"
                            or "mutation"
                            or "group"
                            or "module"
                    || (first.Text == "stream" && second.Text is "query" or "mutation")
                )
            );
    }

    private bool StartsTopLevelDeclarationAt(int start)
    {
        if (StartsStatementWithoutAnnotationsAt(start))
        {
            return true;
        }

        if (!AnnotationReader.StartsAnnotation(_tokens[start]))
        {
            return false;
        }

        var index = start;

        while (index < _tokens.Count && AnnotationReader.StartsAnnotation(_tokens[index]))
        {
            index++;

            if (index + 1 < _tokens.Count && _tokens[index].Kind == TokenKind.DoubleColon)
            {
                index += 2;
            }

            if (index < _tokens.Count && _tokens[index].Kind == TokenKind.LeftParen)
            {
                var depth = 1;
                index++;

                while (
                    index < _tokens.Count && depth > 0 && _tokens[index].Kind != TokenKind.EndOfFile
                )
                {
                    if (_tokens[index].Kind == TokenKind.LeftParen)
                    {
                        depth++;
                    }
                    else if (_tokens[index].Kind == TokenKind.RightParen)
                    {
                        depth--;
                    }

                    index++;
                }
            }
        }

        return index < _tokens.Count && StartsStatementWithoutAnnotationsAt(index);
    }

    private bool StartsMigrationStatement() =>
        Current.Kind switch
        {
            TokenKind.Parameter => true,
            TokenKind.Identifier => Current.Text
                is "module"
                    or "create"
                    or "external"
                    or "adopt"
                    or "alter"
                    or "rename"
                    or "keep"
                    or "restore"
                    or "drop"
                    or "declare"
                    or "sql"
                    or "todo"
                    or "insert"
                    or "update"
                    or "delete"
                    or "without"
                || StartsDatabaseSqlAt(_pos),
            _ => false,
        };

    /// <summary>
    /// Skips what is left of a statement that is not finished, stopping at the end of its line, at <c>;</c>, at
    /// <c>}</c>, or before a declaration that follows it.
    /// </summary>
    public void SkipUnfinished()
    {
        var stopLine = _pos > 0 ? Previous.EndLine : Current.Line;

        while (
            Current.Kind is not (TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.EndOfFile)
            && Current.Line <= stopLine
            && !StartsItem()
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
            if (
                at > start
                && ItemEnd.IsNewLine(_tokens[at - 1], _tokens[at])
                && StartsTopLevelDeclarationAt(at)
            )
            {
                break;
            }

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
