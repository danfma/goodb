using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>The tokens of one file, the place reached in them, and what is wrong with them.</summary>
internal sealed class TokenStream
{
    private readonly string _filePath;
    private readonly string _text;
    private readonly List<Token> _tokens;
    private readonly List<DiagnosticInfo> _diagnostics;
    private readonly IStatementBoundary _boundary;
    private readonly ParenthesisPairs _parentheses;
    private readonly Token? _unclosedComment;
    private int _pos;
    private int _noStatementFrom;
    private int _noStatementTo;

    public TokenStream(
        string filePath,
        string text,
        List<DiagnosticInfo> diagnostics,
        AskedCursor? cursor = null,
        IStatementBoundary? boundary = null
    )
    {
        _filePath = filePath;
        _text = text;
        _boundary = boundary ?? SchemaStatementBoundary.Instance;
        Asked = cursor;

        _tokens = cursor is null
            ? Lexer.Tokenize(text, out _unclosedComment, _boundary.ReadsSqlBodies)
            : AskedTokens.Of(text, out _unclosedComment, cursor);

        _parentheses = new ParenthesisPairs(_tokens, _boundary);
        _diagnostics = diagnostics;
    }

    /// <summary>Reads on from a place in tokens that another parser holds, without the text they come from.</summary>
    public TokenStream(
        string filePath,
        ParenthesisPairs parentheses,
        int position,
        List<DiagnosticInfo> diagnostics
    )
    {
        _filePath = filePath;
        _text = string.Empty;
        _tokens = parentheses.Tokens;
        _diagnostics = diagnostics;
        _boundary = parentheses.Boundary;
        _parentheses = parentheses;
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

    /// <summary>
    /// Whether an index takes an expression in parentheses (106), as it does in a migration alone: a schema names the
    /// computed member.
    /// </summary>
    public bool TakesIndexExpressions => IsMigration;

    /// <summary>Whether what is read is a migration, and no schema.</summary>
    public bool IsMigration { get; init; }

    /// <summary>
    /// Whether the module of a schema declares a function of the name, which then wins over that of the language (105).
    /// Null where that is not known while the file is read, as in a migration: a call by the name alone then says no
    /// library, and <see cref="Schema.LanguageCalls"/> tells later which one it is.
    /// </summary>
    public System.Func<string, bool>? DeclaresFunction { get; init; }

    /// <summary>What the annotations that are read stand for, when a rule of an entity is left outside 'rules'.</summary>
    public OldRuleSite OldRuleSite { get; set; }

    /// <summary>
    /// The positions of the last chain of annotations that was looked past: all of it ends at the same token, so it
    /// is scanned once, however often the parser starts again inside it.
    /// </summary>
    public (int From, int Past) AnnotationsLookedPast { get; set; }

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
        switch (ItemEnd.After(_tokens, _pos, refusesComma: inBlock))
        {
            case AfterItem.Semicolon:
                Advance();

                return true;
            case AfterItem.Comma:
                Report(ItemEnd.Comma(_filePath, Current));
                Advance();

                return true;
            case AfterItem.Ended or AfterItem.Cursor:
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

            if (depth == 0 && (kind == TokenKind.RightBrace || ItemEnd.IsBelow(Current, stopLine)))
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

    /// <summary>Whether a top-level item starts here, for the configured language boundary.</summary>
    public bool StartsItem() => _boundary.StartsItem(_tokens, _pos);

    /// <summary>
    /// Whether a top-level item starts <paramref name="offset"/> tokens ahead of <see cref="Current"/>, for the
    /// configured language boundary.
    /// </summary>
    public bool StartsItemAtOffset(int offset)
    {
        var index = System.Math.Max(0, System.Math.Min(_pos + offset, _tokens.Count - 1));

        return _boundary.StartsItem(_tokens, index);
    }

    /// <summary>
    /// Whether the current position begins a top-level declaration or statement (including any leading annotations
    /// allowed by the configured boundary), for recovering when an enclosing delimiter is missing (090).
    /// </summary>
    public bool StartsStatement()
    {
        if (_pos >= _noStatementFrom && _pos < _noStatementTo)
        {
            return false;
        }

        if (_boundary.StartsStatement(_tokens, _pos, out var nextIndex))
        {
            return true;
        }

        _noStatementFrom = _pos;
        _noStatementTo = nextIndex;

        return false;
    }

    /// <summary>
    /// Skips what is left of a statement that is not finished, stopping at the end of its line, at <c>;</c>, at
    /// <c>}</c>, or before a declaration that follows it.
    /// </summary>
    public void SkipUnfinished()
    {
        var stopLine = _pos > 0 ? Previous.EndLine : Current.Line;

        while (
            Current.Kind is not (TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.EndOfFile)
            && !ItemEnd.IsBelow(Current, stopLine)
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
    /// <param name="readsNow">Whether 'now()' is read, for what refuses it by saying why (061, 063).</param>
    /// <param name="takesFunctions">Whether the functions of a text are called (124), as in a check alone.</param>
    public Expression? ReadCheck(
        string checkedBy,
        bool readsSession = false,
        bool readsNow = false,
        bool takesFunctions = false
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
        )
        {
            TakesFunctionsInCheck = takesFunctions,
            DeclaresFunction = DeclaresFunction,
        };

        var expression = parser.Parse();
        _pos = parser.Position;

        return expression;
    }

    /// <summary>
    /// A value that the body of a function computes (103), read as one of a unit is, or <see langword="null"/> after
    /// reporting why there is none.
    /// </summary>
    /// <param name="parameters">The names of the parameters of the function.</param>
    /// <param name="names">The names that the body gave before.</param>
    /// <param name="module">What the names of the module mean.</param>
    /// <param name="query">What is said of a query, which a body has none of.</param>
    /// <param name="onBrokenType">Told of a type that is refused where it is declared.</param>
    public Expression? ReadComputation(
        ICollection<string> parameters,
        NamesInScope names,
        ModuleNames module,
        NestedQueryRefusal query,
        System.Action onBrokenType
    )
    {
        var parser = new ExpressionParser(
            _filePath,
            _tokens,
            _pos,
            _diagnostics,
            DecodeText,
            parameters,
            inCheck: false,
            names: names,
            said: Said,
            cursor: Asked,
            qualifications: new ModuleQualifications(module)
        )
        {
            NestedQueryRefusal = query,
            HasSession = false,
            TypeNames = module,
            OnBrokenType = onBrokenType,
            // The body says nothing more until it is rewritten, and neither do its calls.
            OnRemovedForm = onBrokenType,
        };

        var value = parser.Parse();
        _pos = parser.Position;

        return value;
    }

    /// <summary>
    /// The expression of an index in a migration (106), from its <c>(</c>, or <see langword="null"/> after reporting why there
    /// is none. Its texts are those of a schema.
    /// </summary>
    public Expression? ReadExpressionOfIndex() =>
        ReadExpressionOfRow(
            DiagnosticDescriptors.InvalidIndexOption,
            reader: "an index",
            "an index is over what one row gives, without an aggregate, a session value or the clock of a time zone"
        );

    /// <summary>The expression of a column that the database keeps, in a migration (116), as that of an index.</summary>
    public Expression? ReadExpressionOfColumn() =>
        ReadExpressionOfRow(
            DiagnosticDescriptors.MigrationSyntaxError,
            reader: "a kept column",
            "a kept column holds what its row gives, without an aggregate, a session value or the clock of a time zone"
        );

    private Expression? ReadExpressionOfRow(
        DiagnosticDescriptor descriptor,
        string reader,
        string unwritable
    )
    {
        var parser = new ExpressionParser(
            _filePath,
            _tokens,
            _pos,
            _diagnostics,
            TextLiteral.DecodeSchema,
            [],
            inCheck: false,
            names: new NamesInScope(),
            said: Said
        )
        {
            TakesUnknownModules = true,
            IsOfAMigration = true,
            HasSession = false,
            // A path starts at a member of the row, so 'slot.session.year' is none of a module (123).
            IsNameAround = _ => true,
            NestedQueryRefusal = new NestedQueryRefusal(
                descriptor,
                $"{reader} reads the members of its row, and no query",
                $"{reader} reads the members of its row, and aggregates nothing"
            ),
        };

        var reported = _diagnostics.Count;
        var expression = parser.Parse();
        _pos = parser.Position;

        if (expression is null || _diagnostics.Count > reported)
        {
            return null;
        }

        if (!ExpressionText.IsWritable(expression))
        {
            Report(descriptor, expression.Location, unwritable);

            return null;
        }

        return expression is GroupedExpression group ? group.Inner : expression;
    }

    private string DecodeText(string raw)
    {
        var value = TextLiteral.Decode(raw, out var unknownEscape);

        if (value is null)
        {
            Error($"'{unknownEscape}' is not an escape; write '\\\\' for a backslash");
        }

        return value ?? raw;
    }

    /// <summary>
    /// The GoodbQL of a check that is written in quotes (061), read as if it stood in the file, so that what is wrong
    /// with it is said at its place; <see langword="null"/> after reporting why there is none.
    /// </summary>
    /// <param name="text">The text token.</param>
    /// <param name="checkedBy">The annotation that holds it, as a refusal names it.</param>
    /// <param name="note">What is added to each refusal of it.</param>
    /// <param name="takesFunctions">Whether the functions of a text are called (124), as in a check alone.</param>
    public Expression? ReadCheckInText(
        Token text,
        string checkedBy,
        string? note,
        bool takesFunctions
    )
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
        )
        {
            TakesFunctionsInCheck = takesFunctions,
            DeclaresFunction = DeclaresFunction,
        };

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
        if (_parentheses.TryGetClosing(content - 1, out var closing))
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

    /// <summary>Says a limit of PostgreSQL alone, which leaves what was read as it is.</summary>
    public void ReportLimitOfPostgreSql(
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) =>
        _diagnostics.Add(
            new DiagnosticInfo(descriptor, location, new EquatableArray<string>(args))
            {
                IsLimitOfPostgreSql = true,
            }
        );

    public static string Describe(Token token) =>
        token.Kind == TokenKind.EndOfFile ? "end of file" : token.Text;
}
