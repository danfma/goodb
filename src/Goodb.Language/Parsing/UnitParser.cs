using System;
using System.Globalization;
using System.Text;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.TypeExtensions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// Result of parsing one GoodbQL unit file (<c>.goql</c>) in a single pass: both <c>query</c> and
/// <c>mutation</c> units share the file. (003 unifies the prior <c>QueryParser</c>/<c>CommandParser</c>.)
/// </summary>
/// <param name="ModuleName">The declared module name (or <c>Goodb.Generated</c> when omitted).</param>
/// <param name="Queries">The parsed read units (<c>query</c>).</param>
/// <param name="Commands">The parsed write units (<c>mutation</c>).</param>
/// <param name="Diagnostics">Diagnostics collected during parsing.</param>
internal readonly record struct UnitParseResult(
    string ModuleName,
    IReadOnlyList<QueryModel> Queries,
    IReadOnlyList<CommandModel> Commands,
    IReadOnlyList<DiagnosticInfo> Diagnostics
)
{
    /// <summary>The queries that the views of the file are read from, each named as its view is (099).</summary>
    public IReadOnlyList<QueryModel> Views { get; init; } = [];

    /// <summary>Whether the file has something the parser refuses, so that a build takes none of its units.</summary>
    public bool IsOfABrokenFile => Diagnostics.Count > 0;
}

/// <summary>
/// Hand-written recursive-descent parser for the 003 LINQ-/SQL-hybrid GoodbQL unit grammar (one pass per
/// <c>.goql</c> file). A unit is <c>('query'|'mutation') snake_name '(' params ')' '{' body '}'</c>; statements
/// are newline-separated with an optional, tolerated <c>;</c>; <c>#</c> starts a line comment (handled by the
/// lexer). Members are alias-qualified (<c>alias.col</c>) and the alias is validated against the subject's
/// declared alias. Removed 002 forms (<c>command</c>, <c>= …</c>, leading-dot, <c>:=</c>, <c>and</c>/<c>or</c>)
/// produce a located migration diagnostic (ORM020) instead of a generic parse error. Produces the existing
/// <see cref="QueryModel"/> / <see cref="CommandModel"/> shapes so the 002 emitters need only small tweaks.
/// </summary>
internal sealed partial class UnitParser
{
    private enum ClauseKind
    {
        Where,
        Let,
        Join,
        Group,
        OrderBy,
        Skip,
        Take,
        Select,
        Pick,
    }

    // Each level of a shape is a few frames of the stack, and a type and a join of the generated code.
    private const int MaxNesting = 32;

    // The words that begin each clause of a query, which the parser reads by and a completion offers.
    private static readonly (string First, string? Second, ClauseKind Kind)[] Clauses =
    [
        ("where", null, ClauseKind.Where),
        ("let", null, ClauseKind.Let),
        ("join", null, ClauseKind.Join),
        ("left", "join", ClauseKind.Join),
        ("group", null, ClauseKind.Group),
        ("order", "by", ClauseKind.OrderBy),
        ("skip", null, ClauseKind.Skip),
        ("take", null, ClauseKind.Take),
        ("select", null, ClauseKind.Select),
        ("pick", null, ClauseKind.Pick),
    ];

    // The words that begin each command, which the parser reads by and a completion offers.
    private static readonly (string Word, CommandKind Kind)[] Commands =
    [
        ("insert", CommandKind.Insert),
        ("update", CommandKind.Update),
        ("delete", CommandKind.Delete),
        (RefreshWord, CommandKind.Refresh),
    ];

    // The words that begin a unit or a group of them; a group holds only units.
    private static readonly string[] Units = ["query", "stream query", "mutation"];

    private const string Group = "group";

    private static readonly string[] UnitsAndGroup = [.. Units, Group];

    private readonly string _filePath;
    private readonly string _source;
    private readonly ModuleNames _moduleNames;

    private readonly ModuleQualifications _qualifications;

    // The aliases that the unit being read introduces, which may not be the name of a module it qualifies by.
    private readonly List<Token> _aliases = [];

    // What is said of the names; none in a build.
    private readonly ParserNames? _said;
    private readonly List<Token> _tokens;
    private readonly List<DiagnosticInfo> _diagnostics = [];

    // The names of 'with' that are seen where the parser stands, and all of those of the unit.
    private readonly HashSet<string> _bindingNames = new(System.StringComparer.Ordinal);
    private readonly HashSet<string> _declaredBindingNames = new(System.StringComparer.Ordinal);
    private readonly HashSet<string> _parameterNames = new(System.StringComparer.Ordinal);
    private readonly HashSet<string> _recordNames = new(System.StringComparer.Ordinal);
    private readonly HashSet<string> _listParameterNames = new(System.StringComparer.Ordinal);
    private readonly HashSet<int> _prefixed = [];

    // Every parameter of the list of the unit, those of a type that is none as well.
    private readonly List<QueryParameter> _declared = [];

    // Those of them that are of a type that is none.
    private readonly List<QueryParameter> _untyped = [];

    // The tokens as written, where the '@' of an annotation still tells it from a name.
    private readonly List<Token> _written;
    private readonly ParenthesisPairs _skipParentheses;

    // The aliases of the commands read so far, each with its command as written.
    private readonly Dictionary<string, string> _commandAliases = new(
        System.StringComparer.Ordinal
    );

    // The names of the blocks being read: a select list is told apart by them, and none is introduced twice.
    private readonly NamesInScope _names = new();

    // Whether what is read is a data statement of a migration (031).
    private readonly bool _isOfAMigration;

    // Where a completion is asked for; none in a build.
    private readonly AskedCursor? _cursor;

    // What a completion sees of the unit being read, beside the names of its query.
    private IReadOnlyList<QueryParameter> _parameters = [];
    private ScopedName? _commandRow;

    // The item of the list that the insert being read takes its rows from, for a completion.
    private ScopedName? _listRow;

    private string? _declaringBinding;

    // The name of the 'with' whose block is being read (070).
    private string? _declaringBlock;

    private bool _isInBlock;
    private int _pos;

    // Set by a unit that names a broken alias, which is reported where the alias is (035).
    private bool _isAbandoned;

    // Whether the unit writes a form that was removed (105) and that is read as what took its place.
    private bool _hasRemovedForms;

    // What the parser could not take of the unit being read (036).
    private bool _leavesParametersOut;
    private CutShortEnd? _end;

    // Only a query reads queries in parentheses.
    private bool _inQuery;
    private bool _withoutFrom;

    // The write whose 'where' (104) or 'set' (112) is being read, which takes aggregates over a query, and whether one is.
    private WriteWithQueries? _write;
    private bool _isInQueryOfWrite;
    private bool _isInMutation;
    private int _parentheses;

    // Whether the query in parentheses being read is written as the value of a member, whose rows 'into' builds (046).
    private bool _isMemberQuery;

    // The value that the shape being read is that of an item of (047); kept only for a completion.
    private Expression? _shapeItem;

    // The levels of expressions around the query in parentheses being read.
    private int _nesting;

    private UnitParser(
        string filePath,
        string source,
        List<Token> tokens,
        ModuleNames names,
        ParserNames? said,
        AskedCursor? cursor = null,
        bool isOfAMigration = false
    )
    {
        _cursor = cursor;
        _isOfAMigration = isOfAMigration;
        _said = said;
        _moduleNames = names;
        _qualifications = new ModuleQualifications(names);
        _names.Reserve(names.Functions);
        _filePath = filePath;
        _source = source;
        _tokens = tokens;
        _written = [.. tokens];
        _skipParentheses = new ParenthesisPairs(_written, SchemaStatementBoundary.Instance);
        ReadPrefixedNames();

        if (cursor is not null)
        {
            cursor.Scope = ScopeHere;
        }
    }

    /// <param name="filePath">The path of the file.</param>
    /// <param name="text">Its text.</param>
    /// <param name="names">The names of its module, from every file of it.</param>
    /// <param name="said">What is told of the names that are read, if anything is.</param>
    /// <param name="cursor">Where a completion is asked for, if one is.</param>
    public static UnitParseResult Parse(
        string filePath,
        string text,
        ModuleNames names,
        ParserNames? said = null,
        AskedCursor? cursor = null
    )
    {
        var tokens = AskedTokens.Of(text, out var unclosedComment, cursor);
        var parser = new UnitParser(filePath, text, tokens, names, said, cursor);

        // Said here for the whole file, whatever declares what is wrong: the schema side reads the same text.
        parser._diagnostics.AddRange(LexicalProblems.Of(filePath, parser._tokens, unclosedComment));

        return parser.ParseFile();
    }

    private Token Current => _tokens[_pos];

    // Says that what `name` names is declared from the token at `from` to the last one read.
    private void Cover(Token name, int from) =>
        _said?.Covers(name, _tokens[from], _tokens[_pos - 1]);

    private Token Peek() => PeekAt(1);

    private Token PeekAt(int offset) => _tokens[System.Math.Min(_pos + offset, _tokens.Count - 1)];

    private bool IsKeyword(string keyword) =>
        Current.Kind == TokenKind.Identifier && Current.Text == keyword;

    private bool IsAtCursor => Current.Kind == TokenKind.Cursor;

    // The cursor where the parser stands on it, and none elsewhere: what is said to it is made only there, so that a build
    // allocates nothing for it.
    private AskedCursor? CursorHere => IsAtCursor ? _cursor : null;

    private static bool IsCursor(Token token) => token.Kind == TokenKind.Cursor;

    private CursorScope ScopeHere() => new(NamesHere(), _parameters, [.. _bindingNames]);

    private IReadOnlyList<ScopedName> NamesHere() =>
        (_listRow, _commandRow) switch
        {
            ({ } item, { } row) => [.. _names.Snapshot(), item, row],
            (null, { } row) => [.. _names.Snapshot(), row],
            _ => _names.Snapshot(),
        };

    // Something that may be written at the cursor, if it stands here.
    // Overloads, so that no list of words is made away from the cursor.
    private void ExpectAtCursor(string word) => CursorHere?.Expects(new ExpectedWords([word]));

    private void ExpectAtCursor(string first, string second) =>
        CursorHere?.Expects(new ExpectedWords([first, second]));

    private void ExpectAtCursor(string[] words) => CursorHere?.Expects(new ExpectedWords(words));

    private UnitParseResult ParseFile()
    {
        var moduleName = ModuleNames.UnnamedModule;
        var queries = new List<QueryModel>();
        var commands = new List<CommandModel>();
        var views = new List<QueryModel>();

        var start = _pos;
        SkipAnnotations();
        var afterAnnotations = _pos;

        if (IsAtCursor && afterAnnotations == 0)
        {
            ExpectAtCursor("module");
        }

        if (IsKeyword("module"))
        {
            _pos++;

            // A declaration that follows `module` is not its name.
            if (SchemaStatementBoundary.StartsModuleName(_written, _pos))
            {
                moduleName = Current.Text;
                _said?.Declare(Current, NameKind.Module);

                if (ReservedNames.OfLanguage(moduleName.Split('.')[0]) is { } reason)
                {
                    ReportName(Current, moduleName, reason);
                }

                _pos++;
                SkipRemovedDatabaseName();
                SkipModuleAnnotations();
                EndModuleDeclaration();
            }
            else
            {
                Error("expected a module name after 'module'");

                if (Current.Kind == TokenKind.Semicolon)
                {
                    _pos++;
                }
            }
        }
        else
        {
            if (Current.Kind != TokenKind.EndOfFile || afterAnnotations > start)
            {
                // Said here for every file, whatever it declares: the schema side reads the same text.
                _diagnostics.Add(Located(DiagnosticDescriptors.MissingModule, _written[start]));
            }

            // What stands there belongs to the first declaration, and is read again with it.
            _pos = start;
        }

        // Of what one who asks at a cursor wants to know, nothing is said after the unit that has it.
        var cursorAt = _cursor is null ? int.MaxValue : _written.FindIndex(IsCursor);

        while (Current.Kind != TokenKind.EndOfFile && _pos <= cursorAt)
        {
            var annotations = SkipAnnotations();
            ExpectAtCursor(UnitsAndGroup);

            if (IsKeyword(Group))
            {
                RefuseAnnotations(annotations);
                ParseGroup(queries, commands);
            }
            else if (
                DeclarationWords.Of(Current) is { HasMembers: true }
                || RecordWord.Is(Current.Text)
            )
            {
                // Schema declarations share the unified .goql file; they are owned by the SchemaParser. A word of a record
                // is passed over in quotes too.
                RecoverToUnitEnd();
            }
            else if (IsKeyword("scalar"))
            {
                SkipScalar();
            }
            else if (IsKeyword("alias"))
            {
                SkipAlias();
            }
            else if (IsKeyword("function"))
            {
                SkipFunction();
            }
            else if (StartsTypeExtension(_pos))
            {
                SkipTypeExtension();
            }
            else if (StartsExtension(_pos))
            {
                SkipExtension();
            }
            else if (IsKeyword("session"))
            {
                SkipSession();
            }
            else if (IsKeyword(ViewWord))
            {
                ParseDeclaredView(
                    views,
                    annotations.Any(x => x.Name == AnnotationCatalog.Materialized)
                );
            }
            else if (Current.Kind != TokenKind.EndOfFile)
            {
                RefuseAnnotations(annotations);
                ParseUnit(queries, commands, inGroup: false);
            }
        }

        return new UnitParseResult(moduleName, queries, commands, _diagnostics) { Views = views };
    }

    // Returns those that were there. What is wrong with how they are written is not reported here: the SchemaParser
    // reports it, except inside a group, whose body it skips and whose caller says where to report.
    private List<Annotation> SkipAnnotations(List<DiagnosticInfo>? report = null)
    {
        var tokens = SkipStream(report);
        var annotations = AnnotationReader.Read(tokens);
        _pos = tokens.Position;

        return annotations;
    }

    // Shares one parenthesis map across skipped schema declarations so matching stays amortized O(N).
    private TokenStream SkipStream(List<DiagnosticInfo>? report = null) =>
        new(_filePath, _skipParentheses, _pos, report ?? []);

    // 028: no annotation exists for a unit yet. Over anything else, the SchemaParser speaks.
    private void RefuseAnnotations(IReadOnlyList<Annotation> annotations)
    {
        var kind =
            IsKeyword("query") || (IsKeyword("stream") && Peek().Text == "query") ? "query"
            : IsKeyword("mutation") || (IsKeyword("stream") && Peek().Text == "mutation")
                ? "mutation"
            : IsKeyword("group") ? "group"
            : null;

        if (kind is null)
        {
            return;
        }

        foreach (var annotation in annotations)
        {
            _diagnostics.Add(
                annotation.Name == AnnotationCatalog.Pure
                    ? AnnotationPlacement.Dangling(annotation)
                    : new DiagnosticInfo(
                        DiagnosticDescriptors.InvalidAnnotationOrTarget,
                        annotation.Location,
                        new EquatableArray<string>([
                            $"no annotation exists for a {kind} yet, '@{annotation.Name}' included",
                        ])
                    )
            );
        }
    }

    private bool IsBraceOnTheSameLine() =>
        Current.Kind == TokenKind.RightBrace && !ItemEnd.IsNewLine(_tokens[_pos - 1], Current);

    // Ends a 'module' declaration (090): accepts ';', a new line, or end of file; reports ORM655 between two items on
    // one line. Nothing is open here for a '}' to close, and so it does not end the line.
    private void EndModuleDeclaration()
    {
        switch (ItemEnd.After(_tokens, _pos, refusesComma: false))
        {
            case AfterItem.Semicolon:
                _pos++;

                return;
            case AfterItem.Ended when !IsBraceOnTheSameLine():
            case AfterItem.Cursor:
                return;
        }

        if (StartsDeclaration(_pos, depth: 0) || _written[_pos].Kind == TokenKind.Parameter)
        {
            _diagnostics.Add(
                ItemEnd.MissingSeparator(_filePath, _written[_pos - 1], _written[_pos])
            );

            return;
        }

        Error(
            $"expected ';' or a new line after the module declaration but found '{Describe(Current)}'"
        );

        var errorLine = Current.Line;

        while (
            Current.Kind is not (TokenKind.EndOfFile or TokenKind.Semicolon)
            && !ItemEnd.IsBelow(Current, errorLine)
            && !StartsDeclaration(_pos, depth: 0)
            && _written[_pos].Kind != TokenKind.Parameter
        )
        {
            _pos++;
        }

        if (Current.Kind == TokenKind.Semicolon)
        {
            _pos++;
        }
    }

    // `scalar Name extending Base @…`, or the block of before annotations.
    private void SkipScalar()
    {
        var tokens = SkipStream();
        ScalarSyntax.Read(tokens);
        _pos = tokens.Position;
    }

    // 'database::extension', or 'extension' and a name (043), which the SchemaParser reads.
    private bool StartsExtension(int index)
    {
        // The last token is the end of the file, which starts and follows nothing.
        Token At(int at) => _tokens[Math.Min(at, _tokens.Count - 1)];

        return ExtensionWord.Starts(At(index), At(index + 1), At(index + 2));
    }

    private bool StartsTypeExtension(int index) =>
        index + 2 < _tokens.Count
        && TypeExtensionSyntax.Starts(_tokens[index], _tokens[index + 1], _tokens[index + 2]);

    // `extension Type { … }` (106), which the SchemaParser reads.
    private void SkipTypeExtension()
    {
        var tokens = SkipStream();
        TypeExtensionSyntax.Read(tokens, _moduleNames);
        _pos = tokens.Position;
    }

    // `function name(…): Type @… = target, …`, which the SchemaParser reads.
    private void SkipFunction()
    {
        var tokens = SkipStream();
        FunctionSyntax.Read(tokens, _moduleNames);
        _pos = tokens.Position;
    }

    // `postgres::extension name @schema("…")`, which the SchemaParser reads.
    private void SkipExtension()
    {
        var tokens = SkipStream();
        ExtensionWord.ReadDeclaration(tokens);
        _pos = tokens.Position;
    }

    // `session name: Type @setting("…")` (041), which the SchemaParser reads and reports.
    private void SkipSession()
    {
        var tokens = SkipStream();
        SessionSyntax.Read(tokens);
        _pos = tokens.Position;
    }

    // `alias Name = Type`, which the SchemaParser reads.
    private void SkipAlias()
    {
        var tokens = SkipStream();
        AliasSyntax.Read(tokens);
        _pos = tokens.Position;
    }

    // The database schema of the module is read, and reported, by the SchemaParser.
    private void SkipRemovedDatabaseName()
    {
        if (!IsKeyword("db") || _tokens[_pos + 1].Kind != TokenKind.LeftParen)
        {
            return;
        }

        while (Current.Kind is not (TokenKind.RightParen or TokenKind.EndOfFile))
        {
            _pos++;
        }

        if (Current.Kind == TokenKind.RightParen)
        {
            _pos++;
        }
    }

    // Those after the name of a module (038), which the SchemaParser reads.
    private void SkipModuleAnnotations()
    {
        var tokens = SkipStream();
        AnnotationReader.ReadOnSameLine(tokens);
        _pos = tokens.Position;
    }

    // group := 'group' snake_name '{' (query | mutation)* '}'   — one level (022).
    private void ParseGroup(List<QueryModel> queries, List<CommandModel> commands)
    {
        var start = _pos;
        _pos++; // 'group'

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a group name after 'group'");
            RecoverToUnitEnd();
            return;
        }

        var authored = Current.Text;
        var groupLocation = LocationOf(Current);
        _said?.Declare(Current, NameKind.Group);
        _said?.Covers(Current, _tokens[_pos - 1], Current);

        if (!GroupName.IsSnakeCase(authored))
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.GroupNameNotSnakeCase, Current, authored)
            );
        }

        _pos++;

        if (!Expect(TokenKind.LeftBrace, "'{' to open the group"))
        {
            RecoverToUnitEnd();
            return;
        }

        var group = GroupName.From(authored);
        var groupQueries = new List<QueryModel>();
        var groupCommands = new List<CommandModel>();

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            // A bare 'group' opens nothing: it is a unit that does not parse, and what follows it is still read.
            if (IsKeyword("group") && IsNamedBlock(_pos))
            {
                _diagnostics.Add(Located(DiagnosticDescriptors.NestedGroup, Current, authored));
                _pos = EndOfUnit(_pos, inGroup: true);
            }
            else
            {
                ParseGroupedUnit(groupQueries, groupCommands);
            }
        }

        Expect(TokenKind.RightBrace, "'}' to close the group");
        _said?.Encloses(_tokens[start + 1], _tokens[start], _tokens[_pos - 1]);

        queries.AddRange(
            groupQueries.Select(x => x with { Group = group, GroupLocation = groupLocation })
        );

        commands.AddRange(
            groupCommands.Select(x => x with { Group = group, GroupLocation = groupLocation })
        );
    }

    private void ParseGroupedUnit(List<QueryModel> queries, List<CommandModel> commands)
    {
        var annotations = SkipAnnotations(_diagnostics);
        ExpectAtCursor(Units);

        // The SchemaParser does not look inside a group.
        if (IsUnit() || IsKeyword(Group))
        {
            RefuseAnnotations(annotations);
        }
        else
        {
            RefuseDangling(annotations);
        }

        if (Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile))
        {
            ParseUnit(queries, commands, inGroup: true);
        }
    }

    private void RefuseDangling(IReadOnlyList<Annotation> annotations)
    {
        foreach (var annotation in annotations)
        {
            _diagnostics.Add(AnnotationPlacement.Dangling(annotation));
        }
    }

    // '@' belongs to the annotations of the schema. A unit that writes it is read as if it had not, so that the prefix
    // is the only thing reported.
    private void ReadPrefixedNames()
    {
        for (var i = 0; i < _tokens.Count; i++)
        {
            if (_tokens[i].Kind == TokenKind.Parameter)
            {
                _tokens[i] = _tokens[i] with { Kind = TokenKind.Identifier };
                _prefixed.Add(i);
            }
        }
    }

    private void ReportPrefixedNames(int start)
    {
        for (var i = start; i < _pos; i++)
        {
            if (_prefixed.Contains(i))
            {
                _diagnostics.Add(
                    Located(DiagnosticDescriptors.PrefixedName, _tokens[i], _tokens[i].Text)
                );
            }
        }
    }

    // Forgets what the unit before it left.
    private void BeginUnit()
    {
        _isAbandoned = false;
        _hasRemovedForms = false;
        _parameters = [];
        _commandRow = null;
        _listRow = null;
        _leavesParametersOut = false;
        _qualifications.Forget();
        _aliases.Clear();
    }

    // 'platform.x' would be read both ways where an alias has the name of a module that is written in front of a name.
    private void RefuseAliasesOfModules()
    {
        foreach (var alias in _aliases.Where(x => _qualifications.QualifiedBy(x.Text)))
        {
            _diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.AliasNamedAsModule,
                    LocationOf(alias),
                    new EquatableArray<string>([alias.Text])
                )
            );
        }
    }

    // A migration is read one file at a time, so the modules of the project are not known where a statement is read; no
    // alias stands before the entity that it names.
    private bool MayBeModule(string name) => _isOfAMigration || _qualifications.IsModule(name);

    // 'module.Name' is read as one name; the position is left on its last token, as after a name of one.
    private Token TypeNameHere()
    {
        if (
            Current.Kind != TokenKind.Identifier
            || Peek().Kind != TokenKind.Dot
            || !MayBeModule(Current.Text)
        )
        {
            return Current;
        }

        var module = Current;
        var name = _tokens[System.Math.Min(_pos + 2, _tokens.Count - 1)];

        if (name.Kind != TokenKind.Identifier)
        {
            return Current;
        }

        _qualifications.Qualifies(module.Text);
        _pos += 2;

        return module with
        {
            Text = QualifiedTypeName.Join(module.Text, name.Text),
            Length = name.Start + name.Length - module.Start,
        };
    }

    // Whether the source begins with a module, and is no collection of a row.
    private bool IsQualifiedSource()
    {
        if (Peek().Kind != TokenKind.Dot || !MayBeModule(Current.Text))
        {
            return false;
        }

        var name = _tokens[System.Math.Min(_pos + 2, _tokens.Count - 1)];

        return name.Kind == TokenKind.Identifier
            && (!_names.IsRow(Current.Text) || _qualifications.IsEntity(Current.Text, name.Text));
    }

    // Parses one unit. One that has an error is skipped whole, wherever its parser stopped, and the syntax errors
    // that follow from its first one are dropped.
    private void ParseUnit(List<QueryModel> queries, List<CommandModel> commands, bool inGroup)
    {
        var start = _pos;
        var reported = _diagnostics.Count;
        var (queried, written) = (queries.Count, commands.Count);
        BeginUnit();
        _end = null;
        _names.Clear();
        _said?.EndUnit();

        ParseDeclaredUnit(queries, commands, inGroup);
        RefuseAliasesOfModules();

        // Whatever else was found wrong with such a unit follows from the alias.
        if (_isAbandoned)
        {
            _diagnostics.RemoveRange(reported, _diagnostics.Count - reported);
            queries.RemoveRange(queried, queries.Count - queried);
            commands.RemoveRange(written, commands.Count - written);
            _pos = EndOfUnit(start, inGroup);
        }
        else if (_diagnostics.Count > reported)
        {
            DropSyntaxErrorsAfter(reported);
            _pos = EndOfUnit(start, inGroup);
        }

        ReportPrefixedNames(start);
    }

    private void DropSyntaxErrorsAfter(int first)
    {
        for (var i = _diagnostics.Count - 1; i > first; i--)
        {
            if (_diagnostics[i].Descriptor == DiagnosticDescriptors.SyntaxError)
            {
                _diagnostics.RemoveAt(i);
            }
        }
    }

    // Where the unit that starts at `start` ends: after the brace that closes its body, or before what belongs to
    // someone else, which is the next declaration or, in a group, the group's own '}'.
    private int EndOfUnit(int start, bool inGroup)
    {
        // A group holds declarations of its own, so only its braces say where it ends.
        var isGroup =
            _tokens[start].Text == "group"
            && (IsNamedBlock(start) || _tokens[start + 1].Kind == TokenKind.LeftBrace);
        var depth = 0;

        var i =
            _tokens[start].Text == "stream" && _tokens[start + 1].Text is "query" or "mutation"
                ? start + 2
                : start + 1;

        for (; _tokens[i].Kind != TokenKind.EndOfFile; i++)
        {
            if (_tokens[i].Kind == TokenKind.LeftBrace)
            {
                depth++;
            }
            else if (_tokens[i].Kind == TokenKind.RightBrace)
            {
                if (depth == 0)
                {
                    break;
                }

                if (--depth == 0)
                {
                    i++;
                    break;
                }
            }
            else if (!isGroup && StartsDeclaration(i, depth))
            {
                break;
            }
        }

        // A unit that lacks its '{' leaves its '}' behind. In a group, the last of a run of them is the group's.
        while (IsRightBrace(i) && (!inGroup || IsRightBrace(i + 1)))
        {
            i++;
        }

        return i;
    }

    // Whether the token at `index` is followed by a name and the brace that opens its body.
    private bool IsNamedBlock(int index) =>
        _tokens[index + 1].Kind == TokenKind.Identifier
        && _tokens[index + 2].Kind == TokenKind.LeftBrace;

    private bool IsRightBrace(int index) => _tokens[index].Kind == TokenKind.RightBrace;

    // Inside braces, only the whole header of a unit is a declaration: the unit before it lacks its '}'.
    private bool StartsDeclaration(int index, int depth) =>
        depth == 0
            ? DeclarationWords.MayStart(_tokens, index)
            : DeclarationWords.StartsHeaderOfUnit(_tokens, index);

    private void ParseDeclaredUnit(
        List<QueryModel> queries,
        List<CommandModel> commands,
        bool inGroup
    )
    {
        if (IsKeyword("stream"))
        {
            ParseStreamUnit(queries);
        }
        else if (IsKeyword("query"))
        {
            ParseDeclaredQuery(queries, streamToken: null);
        }
        else if (IsKeyword("mutation"))
        {
            var start = _pos;
            var command = ParseMutation();

            if (command is not null)
            {
                _said?.Encloses(_tokens[start + 1], _tokens[start], _tokens[_pos - 1]);
                commands.Add(command);
            }
        }
        else if (IsKeyword("command"))
        {
            // Removed 002 form (FR-015): name the construct + replacement.
            Removed(
                "'command' was removed; write 'mutation name(...) { insert|update|delete … }' instead"
            );
        }
        else
        {
            var expected = inGroup
                ? "'query', 'stream query' or 'mutation'"
                : "'entity', 'abstract entity', 'external entity', 'view', 'external view', 'scalar', 'query', 'stream query', 'mutation' or 'group'";

            Error($"unexpected '{Describe(Current)}'; expected {expected}");
        }
    }

    private void ParseStreamUnit(List<QueryModel> queries)
    {
        var streamToken = Current;
        _pos++; // 'stream'
        ExpectAtCursor("query");

        if (IsKeyword("query"))
        {
            ParseDeclaredQuery(queries, streamToken);
        }
        else if (IsKeyword("mutation"))
        {
            _diagnostics.Add(
                Located(
                    DiagnosticDescriptors.InvalidStreamModifier,
                    streamToken,
                    "a mutation cannot be a stream"
                )
            );
        }
        else
        {
            Error($"expected 'query' after 'stream', found '{Describe(Current)}'");
        }
    }

    private void ParseDeclaredQuery(List<QueryModel> queries, Token? streamToken)
    {
        var start = streamToken is null ? _pos : _pos - 1;
        var nameIndex = _pos + 1;
        var query = ParseQuery(streamToken);

        if (query is not null)
        {
            _said?.Encloses(_tokens[nameIndex], _tokens[start], _tokens[_pos - 1]);
            queries.Add(query);
        }
    }

    // query := 'stream'? 'query' snake_name '(' params? ')' '{' from where? (order by)* select '}'
    private QueryModel? ParseQuery(Token? streamToken)
    {
        var start = streamToken is null ? _pos : _pos - 1;
        var nameIndex = _pos + 1;
        _pos++; // 'query'

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a query name after 'query'");
            return null;
        }

        var name = Current.Text;
        var nameLocation = LocationOf(Current);
        _said?.Declare(Current, NameKind.Query);
        _pos++;

        if (!Expect(TokenKind.LeftParen, "'(' to open the parameter list"))
        {
            return null;
        }

        var parameters = ParseParameters(isOfQuery: true);
        Cover(_tokens[nameIndex], start);
        DeclareScope();

        // Removed 002 form: `query Name(...) = select …;`.
        if (Current.Kind == TokenKind.Equals)
        {
            Removed(
                "the '= select …;' form was removed; write 'query name(...) { from alias in Entity … select … }' instead"
            );
            return null;
        }

        if (!Expect(TokenKind.LeftBrace, "'{' to open the query body"))
        {
            return null;
        }

        if (streamToken is null)
        {
            ExpectAtCursor("let", "select");
        }

        if (RefuseAtomicBlockOfQuery() || RefuseCallOfQuery())
        {
            return null;
        }

        if (IsKeyword("group"))
        {
            ReportInvalidGroup(LocationOf(Current), "'group' requires a 'from' clause");

            return null;
        }

        if (!StartsLetsBefore() && (IsKeyword("let") || IsKeyword("select")))
        {
            if (streamToken is { } stream)
            {
                _diagnostics.Add(
                    Located(
                        DiagnosticDescriptors.InvalidStreamModifier,
                        stream,
                        $"query '{name}' has no 'from' and gives one result"
                    )
                );

                return null;
            }

            return ParseRowlessQuery(name, nameLocation, parameters);
        }

        _inQuery = true;
        var block = ParseBlock(isNested: false);
        _inQuery = false;

        if (block is null)
        {
            return null;
        }

        Expect(TokenKind.RightBrace, "'}' to close the query");

        if (!block.HasSelect)
        {
            Error($"query '{name}' is missing a 'select' clause");
        }

        if (streamToken is not null && block.Select.One is { } one)
        {
            RefuseOne(
                one,
                "a 'stream query' gives its rows as they are read; leave 'stream' or 'one' out"
            );
        }

        // What a name or a page nests is measured here, before anything recurses over it.
        if (QueryLimits.Of(block, nameLocation) is var (location, message))
        {
            _diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.SyntaxError,
                    location,
                    new EquatableArray<string>([message])
                )
            );

            return null;
        }

        return new QueryModel(
            name,
            new EquatableArray<QueryParameter>([.. parameters]),
            block,
            NameLocation: nameLocation
        )
        {
            IsStream = streamToken is not null,
            SelectsOneValue = block.Select.IsMemberAlone,
            Unfinished = Unfinished(),
        };
    }

    // rowless := let* 'select' (value | '{' name '=' value, … '}' ('into' Type)?) '}'   (042, 056).
    private QueryModel? ParseRowlessQuery(
        string name,
        LocationInfo nameLocation,
        List<QueryParameter> parameters
    )
    {
        var location = LocationOf(Current);
        var mark = _names.Mark;
        var body = new BlockBody();

        _inQuery = true;
        _withoutFrom = true;

        try
        {
            while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
            {
                if (body.Select is null)
                {
                    if (!ParseRowlessBeforeSelect(name, body))
                    {
                        return null;
                    }

                    continue;
                }

                if (Current.Kind == TokenKind.Semicolon)
                {
                    _pos++;
                    continue;
                }

                RefuseRowless(
                    name,
                    LocationOf(Current),
                    $"its 'select' is followed by '}}', not by '{Describe(Current)}'"
                );

                return null;
            }
        }
        finally
        {
            _inQuery = false;
            _withoutFrom = false;
            _names.ForgetSince(mark);
        }

        if (!Expect(TokenKind.RightBrace, "'}' to close the query"))
        {
            return null;
        }

        if (body.Select is null)
        {
            Error($"query '{name}' is missing a 'select' clause");
            return null;
        }

        var model = new QueryBlockModel(
            string.Empty,
            string.Empty,
            new EquatableArray<NameSegment>([]),
            new EquatableArray<QueryClause>([.. body.Clauses]),
            body.Select,
            location
        );

        if (QueryLimits.Of(model, nameLocation) is var (where, message))
        {
            _diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.SyntaxError,
                    where,
                    new EquatableArray<string>([message])
                )
            );

            return null;
        }

        return new QueryModel(
            name,
            new EquatableArray<QueryParameter>([.. parameters]),
            model,
            NameLocation: nameLocation
        )
        {
            SelectsOneValue = body.SelectsOneValue,
            Unfinished = Unfinished(),
        };
    }

    private bool ParseRowlessBeforeSelect(string name, BlockBody body)
    {
        ExpectAtCursor(["from", "let", "select"]);

        if (IsKeyword("let"))
        {
            return ParseLet(body);
        }

        if (IsKeyword("select"))
        {
            if (ParseRowlessSelect(name) is not var (select, single))
            {
                return false;
            }

            body.Select = select;
            body.SelectsOneValue = single;

            return true;
        }

        if (Current.Kind == TokenKind.Semicolon)
        {
            _pos++;
            return true;
        }

        if (RefuseAtomicBlockOfQuery() || RefuseCallOfQuery())
        {
            return false;
        }

        if (IsKeyword("group"))
        {
            ReportInvalidGroup(LocationOf(Current), "'group' requires a 'from' clause");

            return false;
        }

        if (IsKeyword("for") || ClauseHere() is not null)
        {
            RefuseRowless(
                name,
                LocationOf(Current),
                $"'{Describe(Current)}' belongs to a query with 'from'"
            );

            return false;
        }

        if (UnsupportedClause() is { } unsupported)
        {
            NotYetSupported(unsupported);
            return false;
        }

        if (!DetectRemovedClause())
        {
            RefuseRowless(
                name,
                LocationOf(Current),
                $"unexpected '{Describe(Current)}'; expected 'let' or 'select'"
            );
        }

        return false;
    }

    // The 'select' of a query without 'from': one value or a composition, with optional 'into'.
    private (SelectModel Select, bool IsOneValue)? ParseRowlessSelect(string name)
    {
        _pos++; // 'select'

        if (
            IsKeyword("distinct")
            && Peek().Kind is TokenKind.Identifier or TokenKind.LeftBrace or TokenKind.LeftParen
            && !IsCallOfDistinct()
        )
        {
            RefuseRowless(name, LocationOf(Current), "'distinct' belongs to a query with 'from'");
            return null;
        }

        if (!TakeOneOfSelect(alias: string.Empty, isNested: true, out var one))
        {
            return null;
        }

        if (one is not null)
        {
            RefuseOne(one, "a query without 'from' gives one result already");
        }

        if (ParseRowlessSelection() is not var (select, isOneValue))
        {
            return null;
        }

        if (!isOneValue)
        {
            ExpectAtCursor("into");
        }

        if (IsKeyword("into"))
        {
            if (ParseInto() is not { } into)
            {
                return null;
            }

            select = select with { Into = into };
        }

        return (select, isOneValue);
    }

    private (SelectModel Select, bool IsOneValue)? ParseRowlessSelection()
    {
        if (Current.Kind == TokenKind.LeftBrace)
        {
            return ParseComposition() is { } composed ? (composed, false) : null;
        }

        var location = LocationOf(Current);

        if (ParseExpression() is not { } value)
        {
            return null;
        }

        var member = new CompositionMember(QueryModel.OneValueName, value, location);

        var select = new SelectModel(
            new EquatableArray<SelectedMember>([]),
            Composition: new FreeComposition(new EquatableArray<CompositionMember>([member]))
        );

        return (select, true);
    }

    private void RefuseRowless(string name, LocationInfo location, string problem) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.SelectWithoutFrom,
                location,
                new EquatableArray<string>([name, problem])
            )
        );

    private UnfinishedParts Unfinished() =>
        new(_leavesParametersOut, _end)
        {
            Untyped = new EquatableArray<QueryParameter>([.. _untyped]),
            HasRemovedForms = _hasRemovedForms,
        };

    // block := let* 'from' source clause* select ; a query in parentheses ends at ')'.
    private QueryBlockModel? ParseBlock(
        bool isNested,
        bool isAggregate = false,
        bool isTest = false
    )
    {
        // A query may also start without a 'from' (056), and one in parentheses may not.
        var starts = isNested ? "'from'" : "'from', 'let' or 'select'";

        // Of this block alone, and of none that stands in it.
        var isSourceQuery = _isSourceQuery;
        _isSourceQuery = false;

        var around = _names.Mark;

        if (
            ParseLetsBefore() is not { } letsBefore
            || !ExpectKeyword("from", starts)
            || ParseSource(isNested, isAggregate)
                is not var (alias, source, location, isLetSource, isGroupSource, queries)
        )
        {
            _names.ForgetSince(around);

            return null;
        }

        var mark = _names.Mark;
        var body = new BlockBody
        {
            Projects = ProjectionUseOf(isNested, isAggregate, isGroupSource, isSourceQuery),
            IsTest = isTest && !isGroupSource,
        };
        var isNamedSource = isLetSource || isGroupSource;

        _names.Introduce(
            new ScopedName(
                alias,
                NameOrigin.Row,
                location,
                source.Count == 1 && !isNamedSource ? source[0].Text : null
            )
            {
                // The element of the collection that the source reads.
                Over =
                    _cursor is null || queries.Count > 0 || (source.Count == 1 && !isNamedSource)
                        ? null
                        : new NameExpression(
                            new EquatableArray<NameSegment>([.. source]),
                            location
                        ),
                Queries = queries.Count > 0 ? queries : null,
            }
        );

        while (
            Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile)
            && !(isNested && Current.Kind == TokenKind.RightParen)
            && !EndsAtRulesOfView(isNested)
        )
        {
            if (IsAtCursor)
            {
                _cursor?.Expects(new ExpectedWords(ClausesAfter(body, isNested, isGroupSource)));
                ExpectRowLock(body, isNested);
            }

            if (!ParseQueryClause(alias, body, isNested, mark))
            {
                return null;
            }
        }

        _names.ForgetSince(around);

        return new QueryBlockModel(
            alias,
            string.Join(".", source.Select(x => x.Text)),
            new EquatableArray<NameSegment>([.. source]),
            new EquatableArray<QueryClause>([.. body.Clauses]),
            body.Select ?? new SelectModel(new EquatableArray<SelectedMember>([])),
            location
        )
        {
            Lock = body.Lock,
            HasSelect = body.Select is not null,
            IsLetSource = isLetSource,
            IsGroupSource = isGroupSource,
            SourceQueries = new EquatableArray<SubqueryExpression>([.. queries]),
            LetsBefore = new EquatableArray<LetClause>([.. letsBefore]),
        };
    }

    // What the members of a 'select { … }' of the block are written for, which says what may stand in it.
    private RowMemberUse ProjectionUseOf(
        bool isNested,
        bool isAggregate,
        bool isGroupSource,
        bool isSourceQuery
    )
    {
        if (isSourceQuery || (isAggregate && !isGroupSource))
        {
            return RowMemberUse.ValueProjection;
        }

        if (isNested)
        {
            return RowMemberUse.NestedProjection;
        }

        return _viewName is null ? RowMemberUse.Projection : RowMemberUse.ColumnProjection;
    }

    // Distinct rows are told apart by columns of their own, as those of a view are.
    private static RowMemberUse ProjectionUseOf(RowMemberUse ofBlock, bool isDistinct) =>
        (isDistinct, ofBlock) switch
        {
            (false, _) => ofBlock,
            (true, RowMemberUse.ValueProjection) => RowMemberUse.DistinctValueProjection,
            (true, _) => RowMemberUse.ColumnProjection,
        };

    // Reads the query that starts at 'position', for the expression it is part of.
    private (QueryBlockModel? Query, int Position) ParseSubquery(
        int position,
        int nesting,
        SubqueryRole role
    )
    {
        var isTest = role == SubqueryRole.Test;
        var isAggregate = isTest || role == SubqueryRole.Aggregate;
        _pos = position;

        // Each level is read by the parser, the planner and the renderers in turn, so fewer are taken than of
        // other parentheses.
        if (_parentheses == QueryLimits.MaxQueryNesting)
        {
            Error($"queries in parentheses nest at most {QueryLimits.MaxQueryNesting} deep");

            return (null, _pos);
        }

        var around = _nesting;
        var wasMemberQuery = _isMemberQuery;
        var outerItem = _shapeItem;
        _shapeItem = null;
        _nesting = nesting;
        _isMemberQuery = !isAggregate && IsValueOfAMember(position - 1);
        var selectedNull = _selectsNull;
        _selectsNull = _nextSelectsNull;
        _nextSelectsNull = false;
        _parentheses++;
        var block = ParseBlock(isNested: true, isAggregate, isTest);
        _parentheses--;
        _selectsNull = selectedNull;
        _isMemberQuery = wasMemberQuery;
        _shapeItem = outerItem;
        _nesting = around;

        if (!isAggregate && block is { HasSelect: false })
        {
            Error("a query in parentheses ends with a 'select'");
            return (null, _pos);
        }

        return (block, _pos);
    }

    // Reads the next clause into 'body'. Returns false after reporting why the query cannot be read further.
    private bool ParseQueryClause(string alias, BlockBody body, bool isNested, int blockMark)
    {
        if (body.Lock is not null && body.Select is null && !MayFollowRowLock())
        {
            InvalidRowLock($"'{Describe(Current)}' cannot follow a row lock; only 'select' does");

            return false;
        }

        if (RefuseAtomicBlockOfQuery() || RefuseCallOfQuery())
        {
            return false;
        }

        if (IsKeyword("for"))
        {
            return ParseRowLock(body, isNested);
        }

        switch (ClauseHere())
        {
            case ClauseKind.Where:
                return ParseWhere(body);
            case ClauseKind.Let:
                CheckClauseOrder("let", IsLate("let", body));
                return ParseLet(body);
            case ClauseKind.Join:
                if (body.Group is not null)
                {
                    ReportInvalidGroup(
                        LocationOf(Current),
                        "'join' cannot appear after 'group'; write joins before 'group'"
                    );

                    return false;
                }

                StartClause("join", body);
                return ParseJoin(body);
            case ClauseKind.Group:
                return ParseGroup(body, blockMark);
            case ClauseKind.OrderBy:
                return ParseOrder(body);
            case ClauseKind.Skip:
                return ParseSkip(body);
            case ClauseKind.Take:
                return ParseTake(body);
            case ClauseKind.Pick:
                return ParsePick(body);
            case ClauseKind.Select:
                CheckClauseOrder("select", IsLate("select", body));

                body.Select = ParseSelectClause(alias, isNested, body);

                return body.Select is not null;
        }

        if (Current.Kind == TokenKind.Semicolon)
        {
            _pos++; // tolerated statement separator
            return true;
        }

        if (IsOrWhere())
        {
            Error(
                "'or where' follows a 'where', with no other clause between them; write it right after the 'where' that it is another way to pass"
            );

            return false;
        }

        if (UnsupportedClause() is { } unsupported)
        {
            NotYetSupported(unsupported);
            return false;
        }

        if (RefuseRulesOfView(isNested))
        {
            return false;
        }

        if (!DetectRemovedClause())
        {
            ErrorWhereClauseMayStart(
                $"unexpected '{Describe(Current)}' in the query body; expected 'where', 'let', 'join', 'group', 'order by', 'skip', 'take', 'pick', or 'select'"
            );
        }

        return false;
    }

    private CommandKind? CommandHere()
    {
        foreach (var (word, kind) in Commands)
        {
            if (IsKeyword(word))
            {
                return kind;
            }
        }

        return null;
    }

    private bool IsUnit() =>
        IsKeyword("query")
        || IsKeyword("mutation")
        || (IsKeyword("stream") && Peek().Text is "query" or "mutation");

    // The clause whose words stand here.
    private ClauseKind? ClauseHere()
    {
        foreach (var (first, second, kind) in Clauses)
        {
            if (IsKeyword(first) && (second is null || Peek().Text == second))
            {
                return kind;
            }
        }

        return null;
    }

    private bool ParseWhere(BlockBody body)
    {
        StartClause("where", body);
        _pos++;
        var filters = new List<WhereClause>();

        if (!ParseWherePredicate(filters))
        {
            return false;
        }

        if (ParseAlternatives(filters[0]) is not { } filter)
        {
            return false;
        }

        body.Clauses.Add(filter);

        return true;
    }

    private bool ParseOrder(BlockBody body)
    {
        StartClause("order by", body);
        var first = _pos;
        _pos++;
        var terms = new List<OrderTerm>();
        ParseOrderBy(terms, takesPosition: true);

        var clause = new OrderClause(new EquatableArray<OrderTerm>([.. terms]))
        {
            Text = TextBetween(first, _pos - 1),
        };

        if (clause.HasPosition && ParseWhenOfPosition(first) is var guards)
        {
            if (guards is null)
            {
                return false;
            }

            clause = clause with { When = new EquatableArray<ParameterExpression>([.. guards]) };
        }

        body.Clauses.Add(clause);

        return true;
    }

    private bool ParseSkip(BlockBody body)
    {
        CheckClauseOrder("skip", IsLate("skip", body));
        body.HasSkip = true;

        if (ParsePageBound() is not { } skip)
        {
            return false;
        }

        body.Clauses.Add(new SkipClause(skip));

        return !IsKeyword("per") || RefusePer("skip", skip);
    }

    private bool ParseTake(BlockBody body)
    {
        CheckClauseOrder("take", IsLate("take", body));
        body.HasTake = true;

        if (ParsePageBound() is not { } take)
        {
            return false;
        }

        body.Clauses.Add(new TakeClause(take));

        return !IsKeyword("per") || RefusePer("take", take);
    }

    // The clauses that may follow those that are read.
    private string[] ClausesAfter(BlockBody body, bool isNested, bool isGroupSource = false)
    {
        if (body.Select is not null && _viewName is not null && !isNested)
        {
            return _isMaterialized ? ["rules"] : [];
        }

        if (body.Select is { } select)
        {
            return select.Into is null && TakesInto(select, isNested) ? ["into"] : [];
        }

        if (body.Lock is not null)
        {
            return ["select"];
        }

        if (isGroupSource)
        {
            return ["where", "select"];
        }

        return
        [
            .. Clauses
                .Select(x => x.Second is null ? x.First : x.First + " " + x.Second)
                .Where(x => !IsLate(x, body)),
        ];
    }

    // 'into' builds an object out of named members (ORM059), which the result or a member holds (ORM401). The type of a
    // view is the one that is generated for it (ORM688).
    private bool TakesInto(SelectModel select, bool isNested) =>
        (select.Shape is not null || select.Composition is not null)
        && (!isNested || IsHeldByResultOrMember)
        && _viewName is null;

    private static bool IsLate(string clause, BlockBody body) =>
        clause switch
        {
            "skip" => body.Select is not null || body.HasSkip || body.HasTake,
            "take" => body.Select is not null || body.HasTake,
            "group" => body.Select is not null
                || body.Group is not null
                || body.Clauses.Any(IsOfOrderedRows),
            // It chooses in an order, so it is offered after one.
            "pick" => body.Select is not null || !body.Clauses.Any(x => x is OrderClause),
            "join" or "left join" => body.Select is not null || body.Group is not null,
            _ => body.Select is not null,
        };

    private string? UnsupportedClause() =>
        Current.Text switch
        {
            "window" => "'window' is not supported yet",
            "traverse" => "'traverse' is not supported yet",
            "from" => "a second 'from' is not supported; write 'join' or a query in parentheses",
            _ => null,
        };

    // A clause that filters or orders the rows of a page starts another one.
    private void StartClause(string clause, BlockBody body)
    {
        CheckClauseOrder(clause, IsLate(clause, body));
        body.HasSkip = false;
        body.HasTake = false;
    }

    private void CheckClauseOrder(string clause, bool isLate)
    {
        if (isLate)
        {
            ClauseOrder(clause, "from → where, let, join, order by → skip → take → select");
        }
    }

    // let := 'let' name '=' expression
    private bool ParseLet(BlockBody body)
    {
        var start = _pos;
        _pos++; // 'let'

        if (Current.Kind != TokenKind.Identifier)
        {
            Error($"expected a name after 'let' but found '{Describe(Current)}'");
            return false;
        }

        var name = Current;
        RefuseReservedName(name);
        CheckNewName(name);
        _said?.Declare(name, NameKind.Let);
        _pos++;

        if (!Expect(TokenKind.Equals, "'=' after the name of a 'let'"))
        {
            return false;
        }

        // What names a query may be one of several that are a source (098).
        _nextSelectsNull =
            Current.Kind == TokenKind.LeftParen
            && Peek() is { Kind: TokenKind.Identifier, Text: "from" or "let" };

        // Only what is offered in its 'select' asks for it.
        _isSourceQuery = _nextSelectsNull && _cursor is not null && IsSourceAhead(name.Text);

        var queriesBefore = _sourceQueries;
        var read = ParseExpression();
        _nextSelectsNull = false;
        _isSourceQuery = false;

        if (read is not { } value)
        {
            return false;
        }

        _said?.Covers(name, _tokens[start], _tokens[_pos - 1]);
        body.Clauses.Add(new LetClause(name.Text, value, LocationOf(name)));

        var another = AnotherNameIn(value);

        _names.Introduce(
            new ScopedName(name.Text, NameOrigin.Let, LocationOf(name))
            {
                Value = value,
                Query = another?.Query ?? value.Unwrapped as SubqueryExpression,
                SourceQueries = another?.SourceQueries ?? _sourceQueries - queriesBefore,
            }
        );

        EndLetClause();

        return true;
    }

    // Ends a 'let' binding (090). A clause may follow on the same line, as after any other clause: only another 'let'
    // there takes a ';' or a new line before it.
    private void EndLetClause()
    {
        switch (ItemEnd.After(_tokens, _pos, refusesComma: false))
        {
            case AfterItem.Semicolon:
                _pos++;

                break;
            case AfterItem.SameLine when IsKeyword("let"):
                _diagnostics.Add(ItemEnd.MissingSeparator(_filePath, _tokens[_pos - 1], Current));

                break;
        }
    }

    // join := ['left'] 'join' alias 'in' Entity 'on' expression
    private bool ParseJoin(BlockBody body)
    {
        var start = _pos;
        var isLeft = IsKeyword("left");
        _pos += isLeft ? 2 : 1;

        if (Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.Cursor)
        {
            _cursor?.Takes(new ExpectedWords(["in"]));
        }

        if (
            Current.Kind != TokenKind.Identifier
            || Peek() is not { Kind: TokenKind.Identifier, Text: "in" }
        )
        {
            Error($"expected 'alias in Entity' after 'join' but found '{Describe(Current)}'");
            return false;
        }

        var alias = Current;
        RefuseReservedName(alias);
        CheckNewName(alias);
        _pos += 2;
        CursorHere?.Takes(
            new ExpectedSource(_cursor!.CurrentScope, IsNested: false) { IsJoined = true }
        );

        if (
            Current.Kind != TokenKind.Identifier
            || (Peek().Kind == TokenKind.Dot && !IsQualifiedSource())
        )
        {
            NotYetSupported(
                "'join' takes an entity; a collection or a list as a source is not supported yet"
            );
            return false;
        }

        if (SourceEntity() is not { } entity)
        {
            return false;
        }

        _said?.Declare(alias, NameKind.RowAlias);
        _said?.Describe(alias, entity.Text);
        _pos++;

        if (!ExpectKeyword("on"))
        {
            return false;
        }

        var first = _pos;

        _names.Introduce(
            new ScopedName(alias.Text, NameOrigin.Row, LocationOf(alias), entity.Text)
            {
                MayHaveNoRow = isLeft,
            }
        );

        if (ParseExpression() is not { } condition)
        {
            return false;
        }

        _said?.Covers(alias, _tokens[start], _tokens[_pos - 1]);

        body.Clauses.Add(
            new JoinClause(
                alias.Text,
                entity,
                isLeft,
                condition,
                TextBetween(first, _pos - 1),
                LocationOf(alias)
            )
        );

        return true;
    }

    // A name that a clause introduces shares the scope of the parameters.
    private void CheckNewName(Token token)
    {
        _aliases.Add(token);

        if (ReservedName(token.Text) is { } reason)
        {
            ReportName(token, token.Text, reason);
        }
        else if (_parameterNames.Contains(token.Text))
        {
            ReportName(token, token.Text, "a parameter of the unit has it");
        }
        else if (_names.TakenBecause(token.Text) is { } taken)
        {
            ReportName(token, token.Text, taken);
        }
    }

    // A schema that declares 'function distinct' keeps 'distinct(…)' as the call of it, as it did before 'distinct'
    // was read before a parenthesis.
    private bool IsCallOfDistinct()
    {
        if (Peek().Kind != TokenKind.LeftParen)
        {
            return false;
        }

        _hasDistinctOfTwoReadings = true;

        return _readsDistinctAsCall || _names.IsFunction(DistinctFunction);
    }

    // select := 'distinct'? 'one'? (alias | alias shape | '{' … '}' | value)  ('into' Type)?
    private SelectModel? ParseSelectClause(string alias, bool isNested, BlockBody body)
    {
        var isLocked = body.Lock is not null;
        var group = body.Group;
        _pos++;

        // What is distinct is no row of a table, which a lock needs (ORM491).
        if (!isLocked)
        {
            ExpectAtCursor("distinct");
        }

        var isDistinct =
            IsKeyword("distinct")
            && (group is not null || alias != "distinct")
            && Peek().Kind
                is TokenKind.Identifier
                    or TokenKind.LeftBrace
                    or TokenKind.LeftParen
                    or TokenKind.Cursor
            && !IsCallOfDistinct();

        if (isDistinct)
        {
            _pos++;
        }

        if (RefusalOfOne(isNested, isDistinct) is null)
        {
            ExpectAtCursor(OneWord);
        }

        if (!TakeOneOfSelect(alias, isNested, out var one))
        {
            return null;
        }

        // The rest is read all the same, and the unit is left out for the error.
        if (one is not null && RefusalOfOne(isNested, isDistinct) is { } refusal)
        {
            RefuseOne(one, refusal);
        }

        if (
            ParseSelect(
                alias,
                isNested,
                one is not null,
                group,
                ProjectionUseOf(body.Projects, isDistinct && !body.IgnoresDistinct)
            )
            is not { } select
        )
        {
            return null;
        }

        select = select with { Distinct = isDistinct, One = one };

        // 009 US3: optional `into <Type>` binds what is selected to a user-owned type; 046: also in parentheses.
        if (TakesInto(select, isNested))
        {
            ExpectAtCursor("into");
        }

        if (!IsKeyword("into"))
        {
            return select;
        }

        return ParseInto() is { } into ? select with { Into = into } : null;
    }

    // 'into' and the type after it.
    private IntoTarget? ParseInto()
    {
        var location = LocationOf(Current);
        _pos++;

        return ParseTypeName() is { } type ? new IntoTarget(type, location) : null;
    }

    // source := alias 'in' Entity (FR-024); in parentheses, also a collection or group; in an aggregate, also a 'let'
    private (
        string Alias,
        List<NameSegment> Source,
        LocationInfo Location,
        bool IsLetSource,
        bool IsGroupSource,
        List<SubqueryExpression> Queries
    )? ParseSource(bool isNested, bool isAggregate = false)
    {
        if (Current.Kind != TokenKind.Identifier)
        {
            Error($"expected 'alias in Source' after 'from' but found '{Describe(Current)}'");
            return null;
        }

        if (Peek().Kind == TokenKind.Cursor)
        {
            _cursor?.Takes(new ExpectedWords(["in"]));
        }

        if (Peek().Kind != TokenKind.Identifier || Peek().Text != "in")
        {
            ReportSourceWithoutIn();
            return null;
        }

        var aliasToken = Current;
        var alias = aliasToken.Text;
        _pos += 2; // alias 'in'

        CursorHere?.Takes(
            new ExpectedSource(_cursor!.CurrentScope, isNested)
            {
                IsAggregate = isAggregate,
                IsOfQueries = AlsoFollows(),
            }
        );

        if (StartsSourceQueries(isAggregate))
        {
            if (ParseSourceQueries() is not { } queries)
            {
                return null;
            }

            _said?.Declare(aliasToken, NameKind.RowAlias);
            FinishSource(aliasToken, "(…)");

            return (alias, [], LocationOf(aliasToken), false, false, queries);
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error($"expected an entity name after 'in' but found '{Describe(Current)}'");
            return null;
        }

        if (AlsoFollows())
        {
            NotYetSupported(
                $"'also' joins queries in parentheses; write '(from … in {Current.Text} select {{ … }})'"
            );

            return null;
        }

        var isPath = Peek().Kind is TokenKind.Dot or TokenKind.QuestionDot && !IsQualifiedSource();

        if (isPath && !isNested)
        {
            NotYetSupported(
                "a query reads an entity; a collection as its source is not supported yet"
            );

            return null;
        }

        var origin = isPath || IsQualifiedSource() ? null : _names.OriginOfSource(Current.Text);

        var isGroup = isNested && origin is NameOrigin.Group;
        var isLet = isAggregate && origin is NameOrigin.Let;
        var isRow = isAggregate && origin is NameOrigin.Row;
        var isNamedSource = isPath || isLet || isGroup || isRow;

        if (isNamedSource)
        {
            // The row, group, or let whose collection is read.
            _said?.Use(Current, _names);
        }

        var first = isNamedSource
            ? new NameSegment(Current.Text, LocationOf(Current))
            : SourceEntity();

        if (first is null)
        {
            return null;
        }

        _said?.Declare(aliasToken, NameKind.RowAlias);

        if (!isNamedSource)
        {
            _said?.Describe(aliasToken, first.Text);
        }

        var source = new List<NameSegment> { first };
        _pos++;

        // The collection of a row that a 'left join' may not have found is written with '?.' (026 FR-041).
        while (
            isNested
            && Current.Kind is TokenKind.Dot or TokenKind.QuestionDot
            && Peek().Kind == TokenKind.Identifier
        )
        {
            var isConditional = Current.Kind == TokenKind.QuestionDot;
            _pos++;
            source.Add(new NameSegment(Current.Text, LocationOf(Current), isConditional));
            _pos++;
        }

        if (
            isNested
            && Current.Kind is TokenKind.Dot or TokenKind.QuestionDot
            && Peek().Kind == TokenKind.Cursor
        )
        {
            _pos++;

            var row = new NameExpression(
                new EquatableArray<NameSegment>([.. source]),
                first.Location
            );

            _cursor?.Takes(new ExpectedMember(_cursor.CurrentScope, row) { IsOfSource = true });
        }

        if (source.Count - 1 > ExpressionParser.MaxPathMembers)
        {
            Error(
                $"a member path has at most {ExpressionParser.MaxPathMembers} members after the alias"
            );

            return null;
        }

        FinishSource(aliasToken, source[0].Text);

        return (alias, source, LocationOf(aliasToken), isLet, isGroup, []);
    }

    private void FinishSource(Token aliasToken, string source)
    {
        var alias = aliasToken.Text;
        _said?.Covers(aliasToken, aliasToken, _tokens[_pos - 1]);
        CheckAlias(aliasToken, $"from {alias} in {source}");

        if (_names.TakenBecause(alias) is { } taken)
        {
            ReportName(aliasToken, alias, taken);
        }
    }

    // The entity that the current name is, or an alias of it (035), as the source of a 'from' or of a 'join'; null after
    // reporting that the unit gives the name to what is no source yet.
    private NameSegment? SourceEntity()
    {
        var name = Current.Text;

        if (!IsQualifiedSource() && _names.IsLet(name))
        {
            NotYetSupported(
                $"'{name}' is a 'let', which is not the source of a query yet; use it, or name the collection it reads"
            );

            return null;
        }

        if (_listParameterNames.Contains(name))
        {
            NotYetSupported(
                $"'{name}' is a list parameter, which is not the source of a query yet; a query reads an entity"
            );

            return null;
        }

        return EntityNamed(TypeNameHere());
    }

    private void ReportSourceWithoutIn()
    {
        var entity = Current.Text;
        var next = Peek();

        if (next.Kind == TokenKind.Identifier && !IsReserved(next.Text))
        {
            Removed(
                $"'from {entity} {next.Text}' was replaced; write 'from {next.Text} in {entity}'"
            );

            return;
        }

        var suggestion = $"{char.ToLowerInvariant(entity[0])} in {entity}";
        _diagnostics.Add(Located(DiagnosticDescriptors.MissingAlias, Current, entity, suggestion));
    }

    // type-name := IDENT ('.' IDENT)*  — a (possibly qualified) user record type for `into` (009 US3).
    private string? ParseTypeName()
    {
        if (Current.Kind != TokenKind.Identifier)
        {
            Error($"expected a type name after 'into' but found '{Describe(Current)}'");
            return null;
        }

        var sb = new System.Text.StringBuilder(Current.Text);
        var members = 0;
        _said?.Word(Current, NameKind.RecordType);
        _pos++;
        while (Current.Kind == TokenKind.Dot)
        {
            _pos++;
            if (Current.Kind != TokenKind.Identifier)
            {
                Error("expected an identifier after '.' in the type name");
                return null;
            }

            // The C# compiler recurses over a qualified name, so a type name is limited as a member path is.
            if (++members > ExpressionParser.MaxPathMembers)
            {
                Error(
                    $"a type name has at most {ExpressionParser.MaxPathMembers} parts after the first"
                );

                return null;
            }

            sb.Append('.').Append(Current.Text);
            _said?.Word(Current, NameKind.RecordType);
            _pos++;
        }

        return sb.ToString();
    }

    // mutation := 'mutation' snake_name '(' params? ')' '{' command '}'
    // command  := insert Entity alias '{' assignment* '}' | update Entity alias where set '{' … '}' | delete Entity alias where
    private CommandModel? ParseMutation()
    {
        var start = _pos;
        _pos++; // 'mutation'
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a mutation name after 'mutation'");
            return null;
        }

        var name = Current.Text;
        var nameLocation = LocationOf(Current);
        _said?.Declare(Current, NameKind.Mutation);
        _pos++;

        if (!Expect(TokenKind.LeftParen, "'(' to open the parameter list"))
        {
            return null;
        }

        var parameters = ParseParameters(isOfQuery: false);
        Cover(_tokens[start + 1], start);
        DeclareScope();

        // Removed 002 form: `command Name(...) = insert …;` (now also if a mutation used `=`).
        if (Current.Kind == TokenKind.Equals)
        {
            Removed(
                "the '= insert …;' form was removed; write 'mutation name(...) { insert Entity alias { … } }' instead"
            );
            return null;
        }

        if (!Expect(TokenKind.LeftBrace, "'{' to open the mutation body"))
        {
            return null;
        }

        if (ParseBody(name, parameters) is not { } terminal)
        {
            return null;
        }

        return terminal with
        {
            NameLocation = nameLocation,
            Unfinished = Unfinished(),
        };
    }

    // What follows a bound command may also be a clause of it that was written wrong.
    private bool ExpectEndOfBinding()
    {
        if (ConsumeToken(TokenKind.RightParen))
        {
            return true;
        }

        if (RefuseQueryClauseOfCommand())
        {
            return false;
        }

        ErrorWhereClauseMayStart(
            $"expected ')' to close the bound command but found '{Describe(Current)}'"
        );

        return false;
    }

    // Parses one command core — `insert|update|delete Entity alias <body> [returning]` — without the
    // enclosing mutation braces or binding parens. Shared by `with` bindings and the terminal command.
    // Returns null on error WITHOUT recovering (the caller — ParseMutation — recovers the unit once).
    private CommandModel? ParseCommandCore(string name, List<QueryParameter> parameters)
    {
        CommandKind kind;

        if (IsKeyword("for"))
        {
            Unsupported(ManyRows);
            return null;
        }

        if (
            CommandHere() is { } command
            // A function may be named as a command is, and '(' follows no word of one.
            && !(
                Peek().Kind == TokenKind.LeftParen && _moduleNames.Functions.Contains(Current.Text)
            )
        )
        {
            kind = command;
        }
        else if (IsCallHere() && !_isOfAMigration)
        {
            return ParseCall(name, parameters);
        }
        else
        {
            CursorHere?.Expects(
                new ExpectedWords([
                    .. Commands
                        .Where(x => !_isOfAMigration || x.Kind != CommandKind.Refresh)
                        .Select(x => x.Word),
                ])
            );

            // A 'with' holds what a command gives, and a call gives nothing.
            if (_declaringBinding is null)
            {
                CursorHere?.Expects(new ExpectedCommandCall());
            }

            ErrorWhereClauseMayStart(
                $"expected 'insert', 'update', 'delete', 'refresh' or the call of a function but found '{Describe(Current)}'"
            );

            return null;
        }

        if (kind == CommandKind.Refresh)
        {
            return ParseRefresh(name, parameters);
        }

        _pos++; // kind keyword

        CursorHere?.Takes(
            new ExpectedSource(_cursor!.CurrentScope, IsNested: false) { IsWritten = true }
        );

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected an entity name");
            return null;
        }

        var entityStart = _pos;
        var root = EntityNamed(TypeNameHere());
        var entity = root.Text;
        _pos++;

        var aliasToken = Current;
        var alias = ParseAlias(entity);

        if (alias is null)
        {
            return null;
        }

        _said?.Introduce(aliasToken, NameKind.RowAlias, entity);
        _said?.Covers(aliasToken, _tokens[entityStart - 1], aliasToken);

        var row = new ScopedName(alias, NameOrigin.Row, LocationOf(aliasToken), entity);
        _commandRow = _cursor is null ? null : row;

        if (kind == CommandKind.Insert)
        {
            if (CursorHere is not null && !_isOfAMigration && _declared.Any(IsRecordList))
            {
                ExpectAtCursor("from");
            }

            ExpectAtCursor("matched");
            CursorHere?.Takes(new ExpectedInsertBody(_cursor!.CurrentScope, alias));
        }

        var written = $"{kind.ToString().ToLowerInvariant()} {entity} {alias}";
        CheckAlias(aliasToken, written);

        if (_moduleNames.Functions.Contains(alias))
        {
            ReportName(aliasToken, alias, NamesInScope.TakenByFunction);
        }

        _commandAliases[alias] = written;

        var assignments = new List<Assignment>();
        var filters = new List<WhereClause>();
        var conflict = default(ConflictClause);
        var isWhole = true;

        var rows = default(RowsFromList);

        if (
            kind == CommandKind.Insert
            && IsKeyword("from")
            && !ParseRowsFromList(written, out rows)
        )
        {
            return null;
        }

        if (rows is not null)
        {
            ExpectAtCursor("matched");
            CursorHere?.Takes(new ExpectedInsertBody(_cursor!.CurrentScope, alias));
        }

        if (kind == CommandKind.Delete && IsKeyword("matched"))
        {
            ReportMatchedByOrElse(name, "'matched by' stands only on an 'insert' or an 'update'");
            return null;
        }

        if (kind == CommandKind.Update && IsKeyword("from"))
        {
            ReportMatchedByOrElse(name, "'update' does not take a list");
            return null;
        }

        var (isRead, resolvedKind) = ParseCommandBody(
            kind,
            name,
            row,
            assignments,
            filters,
            out isWhole,
            out conflict,
            out var selection
        );

        kind = resolvedKind;

        // 'returning' reads the rows that are written, not the items.
        var listRow = _listRow;
        _listRow = null;

        if (!isRead)
        {
            return null;
        }

        if (conflict is null && IsOnConflict())
        {
            ReportRemovedOnConflict();
            return null;
        }

        if (conflict is null && IsKeyword("else"))
        {
            ReportMatchedByOrElse(name, "'else' follows an 'insert' or an 'update … matched by'");
            return null;
        }

        if (IsAtCursor)
        {
            _cursor?.Expects(
                new ExpectedWords(
                    kind == CommandKind.Insert && conflict is null
                        ? ["else", "returning"]
                        : ["returning"]
                )
            );
        }

        // Optional `returning` clause shapes the result (FR-017).
        ReturningShape? returning = null;
        LocationInfo? one = null;

        if (IsKeyword("returning"))
        {
            if (_isOfAMigration)
            {
                Unsupported(
                    "'returning' is not written in a migration: a data statement gives no rows"
                );
                return null;
            }

            _pos++;

            if (conflict is not null && RefusePreviousRowReturned(alias))
            {
                return null;
            }

            if (kind != CommandKind.Insert)
            {
                ExpectAtCursor(OneWord);
            }

            if (!TakeOneOfReturning(alias, out one))
            {
                return null;
            }

            if (one is not null && kind == CommandKind.Insert)
            {
                RefuseOne(one, WhyInsertHasNoOne(conflict, rows));
            }

            returning = ParseReturning(
                alias,
                mayGiveNoRow: kind == CommandKind.Insert
                    ? rows is null && conflict is { MayDiscard: true }
                    : one is not null && _cursor is not null && GivesTheResult()
            );

            if (returning is null)
            {
                return null;
            }

            if (IsOnConflict())
            {
                ReportRemovedOnConflict();
                return null;
            }

            if (IsKeyword("else"))
            {
                ReportMatchedByOrElse(name, "'else' comes before 'returning'");
                return null;
            }
        }

        var orderByItem = default(LocationInfo);

        if (kind == CommandKind.Insert && rows is not null && returning is not null)
        {
            ExpectAtCursor("order by");

            if (IsKeyword("order") && !ParseOrderByItem(name, rows, listRow, out orderByItem))
            {
                return null;
            }
        }
        else if (IsOrderBy())
        {
            Report(LocationOf(Current), DiagnosticDescriptors.OrderByWithoutOrderedInsert, name);
            return null;
        }

        return new CommandModel(
            name,
            kind,
            entity,
            alias,
            new EquatableArray<QueryParameter>([.. parameters]),
            new EquatableArray<Assignment>([.. assignments]),
            new EquatableArray<WhereClause>([.. filters]),
            returning,
            Conflict: conflict
        )
        {
            Rows = rows,
            OrderByItem = orderByItem,
            OrderBy = selection.OrderBy,
            Take = selection.Take,
            SkipLocked = selection.SkipLocked,
            RootLocation = root.Location,
            AliasLocation = LocationOf(aliasToken),
            RootAliasName = root.AliasName,
            One = one,
            LeavesAssignmentsOut = !isWhole,
        };
    }

    // 'order by row' on an insert from a list with 'returning' (080). False after reporting why it cannot be read.
    private bool ParseOrderByItem(
        string mutation,
        RowsFromList rows,
        ScopedName? listRow,
        out LocationInfo? location
    )
    {
        location = LocationOf(Current);
        _pos++; // 'order'

        ExpectAtCursor("by");

        if (!ExpectKeyword("by"))
        {
            return false;
        }

        if (IsAtCursor)
        {
            _listRow = listRow;
            ExpectNameAlone(rows.Variable);
            _listRow = null;
        }

        if (Current.Kind != TokenKind.Identifier || Current.Text != rows.Variable)
        {
            Report(
                LocationOf(Current),
                DiagnosticDescriptors.OrderInsertByItemOnly,
                mutation,
                rows.Variable
            );

            return false;
        }

        var next = Peek();

        if (
            next.Kind is TokenKind.Dot or TokenKind.Comma
            || next.Kind == TokenKind.Identifier
                && next.Text is "ascending" or "descending" or "asc" or "desc"
        )
        {
            Report(
                LocationOf(next),
                DiagnosticDescriptors.OrderInsertByItemOnly,
                mutation,
                rows.Variable
            );

            return false;
        }

        _said?.Use(Current);
        _pos++;

        return true;
    }

    private (bool IsRead, CommandKind Kind) ParseCommandBody(
        CommandKind kind,
        string name,
        ScopedName row,
        List<Assignment> assignments,
        List<WhereClause> filters,
        out bool isWhole,
        out ConflictClause? conflict,
        out UpdateSelectionClauses selection
    )
    {
        conflict = null;
        selection = default;
        var alias = row.Text;

        if (kind == CommandKind.Insert)
        {
            return (
                ParseInsertBody(name, alias, assignments, out isWhole, out conflict),
                CommandKind.Insert
            );
        }

        if (kind == CommandKind.Update)
        {
            ExpectAtCursor("matched");

            if (IsKeyword("matched"))
            {
                var read = ParseUpdateMatchedBy(
                    name,
                    alias,
                    assignments,
                    out isWhole,
                    out conflict
                );

                return (read, read ? CommandKind.Insert : CommandKind.Update);
            }
        }

        return (
            ParseFilteredBody(kind, name, row, assignments, filters, out isWhole, out selection),
            kind
        );
    }

    // insert's optional 'matched by', its block, then the 'else' (or legacy 'on conflict') clause it may have.
    // False after reporting why it cannot be read.
    private bool ParseInsertBody(
        string mutation,
        string alias,
        List<Assignment> assignments,
        out bool isWhole,
        out ConflictClause? conflict
    )
    {
        conflict = null;
        isWhole = true;

        var matched = default(MatchedByHeader);

        if (IsKeyword("matched"))
        {
            if (!ParseMatchedBy(alias, out matched))
            {
                return false;
            }

            CursorHere?.Takes(new ExpectedInsertBody(_cursor!.CurrentScope, alias));
        }

        // Before the block, '{' opens the block itself.
        if (Current.Kind != TokenKind.LeftBrace)
        {
            if (RefuseManyRows())
            {
                return false;
            }

            if (Current.Kind == TokenKind.Identifier && JoinedClauseWords.ContainsKey(Current.Text))
            {
                ErrorWhereClauseMayStart("expected '{' to open the insert block");

                return false;
            }
        }

        isWhole = ParseAssignmentBlock(alias, assignments, RowMemberUse.Insert);

        if (RefuseManyRows())
        {
            return false;
        }

        ExpectAtCursor("else");

        if (IsKeyword("else"))
        {
            conflict = ParseInsertElse(mutation, alias, matched);

            return conflict is not null;
        }

        if (matched is not null)
        {
            if (!IsCutShortAfterBlock(isWhole))
            {
                ReportMatchedByOrElse(
                    matched.Location,
                    mutation,
                    "'matched by' requires an 'else' clause ('else keep', 'else discard', or 'else update')"
                );
            }

            return false;
        }

        if (IsOnConflict())
        {
            ReportRemovedOnConflict();

            return false;
        }

        return true;
    }

    // 'from row in list'. False after reporting why it cannot be read.
    private bool ParseRowsFromList(string insert, out RowsFromList? rows)
    {
        rows = null;

        if (_isOfAMigration)
        {
            Report(
                LocationOf(Current),
                DiagnosticDescriptors.UnsupportedListInsert,
                "a migration takes no parameter, so it inserts from no list"
            );

            return false;
        }

        _pos++; // 'from'

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected the name of the item after 'from'");
            return false;
        }

        var variable = Current;
        _pos++;
        CursorHere?.Takes(new ExpectedWords(["in"]));

        if (!ExpectKeyword("in"))
        {
            return false;
        }

        CursorHere?.Takes(new ExpectedRecordList([.. _declared.Where(IsRecordList)]));

        if (Current.Kind != TokenKind.Identifier)
        {
            Report(
                LocationOf(Current),
                DiagnosticDescriptors.NoListOfRecords,
                "'from … in' takes a parameter that is a list of records"
            );

            return false;
        }

        var list = Current;
        _pos++;

        _said?.Introduce(variable, NameKind.RowAlias);
        _said?.Covers(variable, variable, list);

        if (_declared.FirstOrDefault(x => x.Name == list.Text) is { Record: { } record })
        {
            _said?.Describe(variable, record);
        }

        CheckAlias(variable, insert);
        _said?.Use(list);

        rows = new RowsFromList(variable.Text, list.Text, LocationOf(variable), LocationOf(list));

        if (_cursor is not null)
        {
            _listRow = new ScopedName(
                variable.Text,
                NameOrigin.Item,
                LocationOf(variable),
                _declared.FirstOrDefault(x => x.Name == list.Text)?.Record
            );
        }

        return true;
    }

    private static bool IsRecordList(QueryParameter parameter) => parameter.HoldsRecordList;

    // update/delete: 'where' predicate is required, then optional 'order by', 'take', 'skip locked' and 'set { … }' for update.
    private bool ParseFilteredBody(
        CommandKind kind,
        string name,
        ScopedName row,
        List<Assignment> assignments,
        List<WhereClause> filters,
        out bool isWhole,
        out UpdateSelectionClauses selection
    )
    {
        isWhole = true;
        selection = default;

        if (!ExpectKeyword("where"))
        {
            return false;
        }

        if (!ParseFiltersOfWrite(kind, row, filters))
        {
            return false;
        }

        if (IsOrWhere())
        {
            Error(
                $"'or where' is a clause of a query, where 'when' may leave it out; no filter of '{(kind == CommandKind.Update ? "update" : "delete")}' is left out: write '||' in one 'where'"
            );

            return false;
        }

        if (kind != CommandKind.Update)
        {
            if (RefusePickOfCommand(name))
            {
                return false;
            }

            if (IsKeyword("order") || IsKeyword("take") || IsKeyword("skip"))
            {
                ReportInvalidUpdateSelection(
                    LocationOf(Current),
                    $"Mutation '{name}': 'delete' does not support 'order by', 'take', or 'skip locked'"
                );

                return false;
            }

            ExpectAtCursor("where");

            return true;
        }

        if (!ParseUpdateSelection(name, out selection))
        {
            return false;
        }

        if (RefusePickOfCommand(name) || RefuseQueryClauseOfCommand() || !ExpectKeyword("set"))
        {
            return false;
        }

        isWhole = ParseAssignmentsOfUpdate(row, assignments);

        return true;
    }

    // Optional 'order by', 'take', and 'skip locked' clauses of an 'update', each at most once and in that order.
    private bool ParseUpdateSelection(string name, out UpdateSelectionClauses selection)
    {
        selection = default;
        var orderBy = default(EquatableArray<OrderTerm>);
        var orderByLocation = default(LocationInfo);
        var take = default(PageBound);
        var skipLocked = default(LocationInfo);

        if (_isOfAMigration)
        {
            ExpectAtCursor("where");
        }
        else
        {
            CursorHere?.Expects(new ExpectedWords(["where", "order by", "take"]));
        }

        while (true)
        {
            if (IsKeyword("order"))
            {
                if (!ParseUpdateOrderBy(name, take, skipLocked, ref orderByLocation, out orderBy))
                {
                    return false;
                }

                continue;
            }

            if (IsKeyword("take"))
            {
                if (!ParseUpdateTake(name, ref take))
                {
                    return false;
                }

                continue;
            }

            if (IsKeyword("skip"))
            {
                if (!ParseUpdateSkipLocked(name, take, ref skipLocked))
                {
                    return false;
                }

                continue;
            }

            if (IsKeyword("where"))
            {
                ReportInvalidUpdateSelection(
                    LocationOf(Current),
                    $"Mutation '{name}': 'where' must come before 'order by', 'take', and 'skip locked'"
                );

                return false;
            }

            if (
                IsKeyword("matched")
                && (orderByLocation is not null || take is not null || skipLocked is not null)
            )
            {
                Report(LocationOf(Current), DiagnosticDescriptors.UpdateTakeWithMatchedBy, name);

                return false;
            }

            break;
        }

        if (orderByLocation is not null && take is null)
        {
            ReportInvalidUpdateSelection(
                orderByLocation,
                $"Mutation '{name}': 'order by' on an 'update' requires 'take'"
            );

            return false;
        }

        selection = new UpdateSelectionClauses(orderBy, take, skipLocked);

        return true;
    }

    private bool ParseUpdateOrderBy(
        string name,
        PageBound? take,
        LocationInfo? skipLocked,
        ref LocationInfo? orderByLocation,
        out EquatableArray<OrderTerm> orderBy
    )
    {
        orderBy = default;

        if (_isOfAMigration)
        {
            ReportInvalidUpdateSelection(
                LocationOf(Current),
                "'order by' is not supported on an 'update' in a migration"
            );

            return false;
        }

        if (orderByLocation is not null)
        {
            ReportInvalidUpdateSelection(
                LocationOf(Current),
                $"Mutation '{name}': 'order by' may appear at most once on an 'update'"
            );

            return false;
        }

        if (take is not null || skipLocked is not null)
        {
            ReportInvalidUpdateSelection(
                LocationOf(Current),
                $"Mutation '{name}': 'order by' must come before 'take'"
            );

            return false;
        }

        orderByLocation = LocationOf(Current);
        _pos++;

        var terms = new List<OrderTerm>();
        var errorsBefore = _diagnostics.Count;
        ParseOrderBy(terms);

        if (terms.Count == 0 || _diagnostics.Count > errorsBefore)
        {
            return false;
        }

        orderBy = new EquatableArray<OrderTerm>([.. terms]);
        ExpectAtCursor("take");

        return true;
    }

    private bool ParseUpdateTake(string name, ref PageBound? take)
    {
        if (_isOfAMigration)
        {
            ReportInvalidUpdateSelection(
                LocationOf(Current),
                "'take' is not supported on an 'update' in a migration"
            );

            return false;
        }

        if (take is not null)
        {
            ReportInvalidUpdateSelection(
                LocationOf(Current),
                $"Mutation '{name}': 'take' may appear at most once on an 'update'"
            );

            return false;
        }

        if (ParsePageBound(allowWhen: false) is not { } bound)
        {
            return false;
        }

        if (IsKeyword("when"))
        {
            ReportInvalidUpdateSelection(
                LocationOf(Current),
                $"Mutation '{name}': 'when' is not allowed on 'take' in a mutation"
            );

            return false;
        }

        take = bound;
        ExpectAtCursor("set");
        CursorHere?.Expects(new ExpectedRowLock(_cursor!.CurrentScope, ["skip locked"], []));

        return true;
    }

    private bool ParseUpdateSkipLocked(string name, PageBound? take, ref LocationInfo? skipLocked)
    {
        if (_isOfAMigration)
        {
            ReportInvalidUpdateSelection(
                LocationOf(Current),
                "'skip locked' is not supported on an 'update' in a migration"
            );

            return false;
        }

        var skipLocation = LocationOf(Current);
        _pos++;

        if (take is not null && skipLocked is null)
        {
            CursorHere?.Expects(new ExpectedRowLock(_cursor!.CurrentScope, ["locked"], []));
        }

        if (!IsKeyword("locked"))
        {
            ReportInvalidUpdateSelection(
                skipLocation,
                $"Mutation '{name}': 'skip' with a row count is not allowed on an 'update'; only 'skip locked' after 'take' is supported"
            );

            return false;
        }

        _pos++;

        if (skipLocked is not null)
        {
            ReportInvalidUpdateSelection(
                skipLocation,
                $"Mutation '{name}': 'skip locked' may appear at most once on an 'update'"
            );

            return false;
        }

        if (take is null)
        {
            var detail = IsKeyword("take")
                ? "'skip locked' must come after 'take'"
                : "'skip locked' on an 'update' requires 'take'";

            ReportInvalidUpdateSelection(skipLocation, $"Mutation '{name}': {detail}");

            return false;
        }

        skipLocked = skipLocation;
        ExpectAtCursor("set");

        return true;
    }

    private void ReportInvalidUpdateSelection(LocationInfo location, string message) =>
        Report(location, DiagnosticDescriptors.InvalidUpdateSelection, message);

    // alias := IDENT (required; missing → ORM021). A reserved clause/keyword token cannot be an alias (so
    // `from Widget where …` reports a missing alias rather than swallowing `where`). The entity name is
    // reused only for the message.
    private string? ParseAlias(string entity)
    {
        if (Current.Kind != TokenKind.Identifier || IsReserved(Current.Text))
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.MissingAlias, Current, entity, entity + " x")
            );

            return null;
        }

        var alias = Current.Text;
        _pos++;
        return alias;
    }

    // These may follow a subject, so none of them can be its alias. 'order', 'let', 'join' and 'left' start a clause
    // too, and are free as aliases: an alias is read before any clause can start.
    private static bool IsReserved(string text) =>
        ClauseWords.Contains(text) && text is not ("order" or "let" or "join" or "left");

    // The generated method declares its own names with this prefix, in the scope of these.
    private void RefuseReservedName(Token name)
    {
        if (name.Text.StartsWith(ReservedNames.Prefix, System.StringComparison.Ordinal))
        {
            _diagnostics.Add(Located(DiagnosticDescriptors.ReservedPrefixName, name, name.Text));
        }
    }

    // The alias of a row is a name of the scope of its command, which sees the parameters and the bindings around it.
    private void CheckAlias(Token token, string subject)
    {
        var alias = token.Text;
        _aliases.Add(token);

        var other =
            _parameterNames.Contains(alias) ? "parameter"
            : alias == _declaringBinding
            || alias == _declaringBlock
            || _bindingNames.Contains(alias)
                ? "'with' binding"
            : null;

        if (other is not null)
        {
            ReportName(token, alias, SharedByAlias(subject, other, alias));
        }
        else if (ReservedNames.OfLanguage(alias) is { } reason)
        {
            ReportName(token, alias, reason);
        }
    }

    private void CheckBindingName(Token token)
    {
        var name = token.Text;

        if (ReservedName(name) is { } reason)
        {
            ReportName(token, name, reason);
        }
        else if (_commandAliases.TryGetValue(name, out var subject))
        {
            ReportName(token, name, SharedByAlias(subject, "'with' binding", name));
        }
    }

    private void DeclareScope()
    {
        _commandAliases.Clear();
        _bindingNames.Clear();
        _declaredBindingNames.Clear();
        _parameterNames.Clear();
        _sourceQueries = 0;
        _parameterNames.UnionWith(_declared.Select(x => x.Name));
        _recordNames.Clear();
        _recordNames.UnionWith(_declared.Where(x => x.Record is not null).Select(x => x.Name));
        _listParameterNames.Clear();
        _listParameterNames.UnionWith(_declared.Where(x => x.IsList).Select(x => x.Name));
    }

    // Parameters and bindings are all declared in the scope of the generated method, where a name means one thing.
    private void RefuseRepeatedName(Token name, bool isParameter, bool isBinding)
    {
        var first =
            isParameter ? "a parameter"
            : isBinding ? "a binding"
            : null;

        if (first is not null)
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.RepeatedUnitName, name, name.Text, first)
            );
        }
    }

    // parameters := name ':' type ['?'] ['=' default] (',' …)* ')' (FR-010, FR-022, FR-023, 100)
    private List<QueryParameter> ParseParameters(bool isOfQuery)
    {
        _isInMutation = !isOfQuery;
        var parameters = new List<QueryParameter>();
        var declarations = new List<Token>();
        _declared.Clear();
        _untyped.Clear();

        while (Current.Kind != TokenKind.RightParen && Current.Kind != TokenKind.EndOfFile)
        {
            if (Current.Kind != TokenKind.Identifier)
            {
                Error("expected a parameter name");
                _leavesParametersOut = true;
                break;
            }

            var declaration = Current;

            RefuseReservedName(declaration);

            RefuseRepeatedName(
                declaration,
                isParameter: _declared.Any(x => x.Name == declaration.Text),
                isBinding: false
            );

            _pos++;
            Expect(TokenKind.Colon, "':' between the parameter name and its type");

            var parameter = ParseParameterDeclaration(declaration, isOfQuery);

            if (parameter is null)
            {
                _leavesParametersOut = true;
                break;
            }

            _said?.Introduce(declaration, NameKind.Parameter);
            _said?.Covers(declaration, declaration, _tokens[_pos - 1]);
            _said?.Describe(declaration, parameter.DeclaredAs);
            _declared.Add(parameter);
            declarations.Add(declaration);

            // One of a type that is none is left out as well: what its uses would be told follows from that (036).
            // The name of an entity is looked for by the rules of the unit (040).
            if (
                parameter.EntityTypeLocation is not null
                || TypeMap.TryMap(parameter.DslType, out _)
            )
            {
                parameters.Add(parameter);
            }
            else
            {
                _leavesParametersOut = true;
                _untyped.Add(parameter);
            }

            if (Current.Kind == TokenKind.Comma)
            {
                _pos++;
            }
        }

        Expect(TokenKind.RightParen, "')' to close the parameter list");
        _parameters = parameters;
        CheckDeclarations(declarations);

        return parameters;
    }

    private QueryParameter? ParseParameterType(string name)
    {
        if (ParseTypeOfParameter(name) is not { } typed)
        {
            return null;
        }

        var parameter = ParseMayBeMissing(typed);

        if (
            IsAtCursor
            && parameter.EntityTypeLocation is not null
            && parameter.Record is null
            && !parameter.IsList
        )
        {
            ExpectAtCursor("by");
        }

        return IsKeyword("by") ? ParseParameterByClause(name, parameter) : parameter;
    }

    // The '?' after the type.
    private QueryParameter ParseMayBeMissing(QueryParameter parameter)
    {
        if (Current.Kind != TokenKind.Question)
        {
            return parameter;
        }

        _pos++;

        return parameter with
        {
            MayBeMissing = true,
        };
    }

    // Reads `by (part1, part2, …)` on a unit parameter (086). Refuses `shared`, missing parens, empty lists,
    // trailing `?`, and `by` on non-entity types with ORM633.
    private QueryParameter ParseParameterByClause(string name, QueryParameter parameter)
    {
        var byLocation = LocationOf(Current);
        _pos++; // 'by'

        if (
            parameter.EntityTypeLocation is null
            || parameter.IsList
            || parameter.RecordCollection is not null
            || parameter.Record is not null
        )
        {
            return RejectNonEntityParameterByClause(name, parameter, byLocation);
        }

        if (Current.Kind != TokenKind.LeftParen)
        {
            SkipParameterByWithoutParens();

            Report(
                byLocation,
                DiagnosticDescriptors.InvalidKeyParameterClause,
                $"Parameter '{name}' has an invalid 'by' clause: parentheses are required after 'by', as in '{parameter.DslType} by (code)'"
            );

            return ConsumeTrailingParameterQuestion(name, parameter, byLocation, default, true);
        }

        _pos++; // '('
        var opened = _pos;

        if (IsAtCursor)
        {
            OfferParameterKeyPart(name, parameter.DslType, []);
        }

        if (Current.Kind == TokenKind.RightParen)
        {
            _pos++;

            if (!HasCursorSince(opened))
            {
                Report(
                    byLocation,
                    DiagnosticDescriptors.InvalidKeyParameterClause,
                    $"Parameter '{name}' has an empty 'by ()' clause; list the target key parts inside the parentheses"
                );
            }

            return ConsumeTrailingParameterQuestion(name, parameter, byLocation, default, true);
        }

        var (parts, invalid) = ParseParameterKeyParts(name, parameter.DslType, opened);

        return ConsumeTrailingParameterQuestion(name, parameter, byLocation, parts, invalid);
    }

    private QueryParameter RejectNonEntityParameterByClause(
        string name,
        QueryParameter parameter,
        LocationInfo byLocation
    )
    {
        SkipParameterByClause();

        var kind = parameter.Record is not null ? "a record" : "a non-entity type";

        Report(
            byLocation,
            DiagnosticDescriptors.InvalidKeyParameterClause,
            $"Parameter '{name}' cannot use 'by (…)' on {kind}; 'by (…)' is only valid on an entity key parameter"
        );

        return parameter with
        {
            ByLocation = byLocation,
            HasInvalidKeyClause = true,
        };
    }

    private void OfferParameterKeyPart(
        string parameterName,
        string targetType,
        IReadOnlyList<ReferenceByPart> written,
        string? dottedReference = null
    ) =>
        _cursor?.Takes(
            new ExpectedReferenceKeyPart(
                new WrittenMember(string.Empty, parameterName),
                targetType,
                written,
                dottedReference is null
                    ? ReferenceKeyPartPosition.TargetPart
                    : ReferenceKeyPartPosition.DottedPart
            )
            {
                Part = dottedReference,
            }
        );

    private (EquatableArray<ReferenceByPart> Parts, bool Invalid) ParseParameterKeyParts(
        string name,
        string targetType,
        int opened
    )
    {
        var parts = new List<ReferenceByPart>();
        var invalid = false;

        while (true)
        {
            if (IsAtCursor)
            {
                OfferParameterKeyPart(name, targetType, parts);
                _pos++;

                break;
            }

            var (part, partInvalid, stop) = ParseParameterKeyPart(name, targetType, parts);
            invalid |= partInvalid;

            if (stop)
            {
                break;
            }

            if (part is not null)
            {
                parts.Add(part);
            }

            if (Current.Kind == TokenKind.Comma)
            {
                _pos++;

                continue;
            }

            if (Current.Kind == TokenKind.RightParen)
            {
                _pos++;

                break;
            }

            if (!HasCursorSince(opened))
            {
                Report(
                    LocationOf(Current),
                    DiagnosticDescriptors.InvalidKeyParameterClause,
                    $"Parameter '{name}': expected ')' to close 'by (' but found '{Describe(Current)}'"
                );

                invalid = true;
            }

            SkipPastParameterCloseParen();

            break;
        }

        return (new EquatableArray<ReferenceByPart>([.. parts]), invalid);
    }

    private (ReferenceByPart? Part, bool Invalid, bool Stop) ParseParameterKeyPart(
        string name,
        string targetType,
        IReadOnlyList<ReferenceByPart> written
    )
    {
        if (Current.Kind != TokenKind.Identifier)
        {
            Report(
                LocationOf(Current),
                DiagnosticDescriptors.InvalidKeyParameterClause,
                $"Parameter '{name}': expected a member of '{targetType}' in 'by (…)'"
            );

            SkipPastParameterCloseParen();

            return (null, true, true);
        }

        var partToken = Current;
        var partLocation = LocationOf(partToken);
        var partText = partToken.Text;

        _said?.MemberOf(targetType, partLocation, partText);
        _pos++;

        if (Current.Kind == TokenKind.Dot)
        {
            _pos++;

            if (IsAtCursor)
            {
                OfferParameterKeyPart(name, targetType, written, partText);
            }

            if (Current.Kind != TokenKind.Identifier)
            {
                Report(
                    LocationOf(Current),
                    DiagnosticDescriptors.InvalidKeyParameterClause,
                    $"Parameter '{name}': expected a part name after '{partText}.' in 'by (…)'"
                );

                SkipPastParameterCloseParen();

                return (null, true, true);
            }

            var subToken = Current;

            _said?.ReferencePartOf(targetType, partText, LocationOf(subToken), subToken.Text);

            partText = $"{partText}.{subToken.Text}";
            _pos++;
        }

        var invalid = RejectDisallowedParameterKeyword(name, targetType, partText);

        var part = new ReferenceByPart(
            partText,
            SharedWith: null,
            partLocation,
            SharedLocation: null
        );

        return (part, invalid, false);
    }

    private bool RejectDisallowedParameterKeyword(string name, string targetType, string partText)
    {
        if (!IsKeyword("shared") && !IsKeyword("with"))
        {
            return false;
        }

        var badLoc = LocationOf(Current);
        var keyword = Current.Text;
        _pos++;

        if (keyword == "shared" && IsKeyword("with"))
        {
            _pos++;

            if (Current.Kind == TokenKind.Identifier)
            {
                _pos++;
            }
        }
        else if (keyword == "with" && Current.Kind == TokenKind.Identifier)
        {
            _pos++;
        }

        Report(
            badLoc,
            DiagnosticDescriptors.InvalidKeyParameterClause,
            $"Parameter '{name}': '{keyword}' is not allowed in a parameter key; list the target key parts alone, as in '{targetType} by ({partText})'"
        );

        return true;
    }

    private QueryParameter ConsumeTrailingParameterQuestion(
        string name,
        QueryParameter parameter,
        LocationInfo byLocation,
        EquatableArray<ReferenceByPart> parts,
        bool invalid
    )
    {
        var hasTrailingQuestion = Current.Kind == TokenKind.Question;

        if (hasTrailingQuestion)
        {
            var questionLoc = LocationOf(Current);
            _pos++;

            Report(
                questionLoc,
                DiagnosticDescriptors.InvalidKeyParameterClause,
                $"Parameter '{name}': '?' stands on the type before 'by', as in '{parameter.DslType}? by (…)'"
            );
        }

        return parameter with
        {
            MayBeMissing = parameter.MayBeMissing || hasTrailingQuestion,
            KeyParts = parts,
            ByLocation = byLocation,
            HasInvalidKeyClause = invalid || hasTrailingQuestion,
        };
    }

    private void SkipParameterByClause()
    {
        if (Current.Kind == TokenKind.LeftParen)
        {
            _pos++;
            SkipPastParameterCloseParen();
        }
        else
        {
            SkipParameterByWithoutParens();
        }

        if (Current.Kind == TokenKind.Question)
        {
            _pos++;
        }
    }

    private void SkipPastParameterCloseParen()
    {
        var depth = 1;

        while (Current.Kind != TokenKind.EndOfFile && depth > 0)
        {
            if (Current.Kind == TokenKind.LeftParen)
            {
                depth++;
            }
            else if (Current.Kind == TokenKind.RightParen)
            {
                depth--;
            }

            _pos++;
        }
    }

    private void SkipParameterByWithoutParens()
    {
        while (
            Current.Kind
                is not (
                    TokenKind.Comma
                    or TokenKind.RightParen
                    or TokenKind.LeftBrace
                    or TokenKind.Question
                    or TokenKind.EndOfFile
                )
        )
        {
            _pos++;
        }
    }

    private bool HasCursorSince(int position)
    {
        for (var i = position; i < _pos && i < _tokens.Count; i++)
        {
            if (_tokens[i].Kind == TokenKind.Cursor)
            {
                return true;
            }
        }

        return false;
    }

    private QueryParameter? ParseTypeOfParameter(string name)
    {
        TakeTypeAtCursor(TypePlace.Parameter, IsFollowedByBy());

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a parameter type");
            return null;
        }

        // An alias of a `List` is the `List` it names (035).
        var wholeToken = TypeNameHere();
        var wholeName = wholeToken.Text;
        var whole = ResolveOrAbandon(wholeName);

        if (whole is AliasMeaning.OfCollection { Collection: { Kind: ReferenceKind.List } list })
        {
            _said?.Type(wholeToken);
            _pos++;

            return ValueParameter(name, list.Name, LocationOf(wholeToken), isList: true, wholeName);
        }

        if (whole is AliasMeaning.OfCollection { Collection: var aliased })
        {
            var location = LocationOf(wholeToken);
            _said?.Type(wholeToken);
            _pos++;

            return CollectionParameter(
                name,
                aliased,
                new CollectionPlaces(location, location, location)
            );
        }

        if (CollectionKindHere() is { } kind)
        {
            return ParseCollectionParameter(name, kind);
        }

        var isList = Current.Text == "List" && Peek().Kind == TokenKind.LeftAngle;

        if (isList)
        {
            _said?.Word(Current, NameKind.CollectionType);
            _pos += 2;
            TakeTypeAtCursor(TypePlace.ListElement);
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected the type of the values of the list");
            return null;
        }

        var element = isList ? TypeNameHere() : wholeToken;
        var written = element.Text;
        var meaning = isList ? ResolveOrAbandon(written) : whole;
        var dslType = meaning is AliasMeaning.OfType type ? type.Type : written;
        _said?.Type(element);
        _pos++;
        RefuseSizeOfParameter(name);

        var parameter = ValueParameter(name, dslType, LocationOf(element), isList, written);

        if (isList)
        {
            Expect(TokenKind.RightAngle, "'>' to close 'List<'");
        }

        return parameter;
    }

    // The size is of a column, and a parameter is a value (079).
    private void RefuseSizeOfParameter(string name)
    {
        if (
            Current.Kind != TokenKind.LeftParen
            || (Peek().Kind == TokenKind.Identifier && PeekAt(2).Kind == TokenKind.Colon)
        )
        {
            return;
        }

        Report(
            LocationOf(Current),
            DiagnosticDescriptors.MisplacedTypeSize,
            $"Parameter '{name}'",
            "the size is of a column, and a parameter has none"
        );

        while (
            Current.Kind is not (TokenKind.RightParen or TokenKind.EndOfFile or TokenKind.LeftBrace)
        )
        {
            _pos++;
        }

        _pos += Current.Kind == TokenKind.RightParen ? 1 : 0;
    }

    private void TakeTypeAtCursor(TypePlace place, bool namesItsKey = false) =>
        CursorHere?.Takes(new ExpectedType(place, []) { NamesItsKey = namesItsKey });

    // Whether 'by', with or without '?' in front, follows the word at the cursor (086).
    private bool IsFollowedByBy()
    {
        var next = Peek().Kind == TokenKind.Question ? PeekAt(2) : Peek();

        return next is { Kind: TokenKind.Identifier, Text: "by" };
    }

    // 'Set<', 'Bag<' or 'Map<'; a 'List<' is read with the lists of 'in'.
    private ReferenceKind? CollectionKindHere() =>
        Peek().Kind == TokenKind.LeftAngle
        && CollectionSyntax.KindOf(Current.Text) is { } kind
        && kind != ReferenceKind.List
            ? kind
            : null;

    private QueryParameter? ParseCollectionParameter(string name, ReferenceKind kind)
    {
        var location = LocationOf(Current);
        _said?.Word(Current, NameKind.CollectionType);
        _pos += 2;

        if (kind == ReferenceKind.Map)
        {
            TakeTypeAtCursor(TypePlace.ParameterKey);
        }

        var key = kind == ReferenceKind.Map ? ParseKeyType(name) : null;
        var mayHoldRecords = MayHoldRecords(kind);

        CursorHere?.Takes(
            new ExpectedType(TypePlace.ParameterElement, []) { RefusesRecord = !mayHoldRecords }
        );

        var element = TypeNameHere();

        if (element.Kind != TokenKind.Identifier || (kind == ReferenceKind.Map && key is null))
        {
            Error("expected the type of the values of the collection");

            return null;
        }

        if (key is { } keyWritten)
        {
            _said?.Type(keyWritten);
        }

        _said?.Type(element);
        _pos++;
        RefuseSizeOfParameter(name);

        var places = new CollectionPlaces(
            location,
            LocationOf(key ?? element),
            LocationOf(element)
        );

        return Expect(TokenKind.RightAngle, "'>' to close the collection type")
            ? CollectionParameter(name, new TypeReference(element.Text, kind, key?.Text), places)
            : null;
    }

    // The 'K,' of 'Map<K, V>', or null without it.
    private Token? ParseKeyType(string name)
    {
        var start = _pos;
        var key = TypeNameHere();

        if (Current.Kind != TokenKind.Identifier)
        {
            _pos = start;

            return null;
        }

        _pos++;
        RefuseSizeOfParameter(name);

        if (Current.Kind != TokenKind.Comma)
        {
            _pos = start;

            return null;
        }

        _pos++;

        return key;
    }

    // A parameter that is a whole collection (037); it takes the types that a collection of values holds.
    private QueryParameter CollectionParameter(
        string name,
        TypeReference written,
        CollectionPlaces places
    )
    {
        var isElementAmbiguous = ReportsAmbiguousType(written.Name, name, places.Element);

        var isKeyAmbiguous =
            written.KeyType is { } asked && ReportsAmbiguousType(asked, name, places.Key);

        if (isElementAmbiguous || isKeyAmbiguous)
        {
            return new QueryParameter(name, written.Name, string.Empty);
        }

        var type = new ValueCollectionType(
            written.Kind,
            TypeNamed(written.Name),
            written.KeyType is { } writtenKey ? TypeNamed(writtenKey) : null
        );

        _isAbandoned |= _moduleNames.RefusedScalars.Any(x => x == type.Element || x == type.Key);

        // A List of a record is read with the lists of 'in'.
        if (
            _moduleNames.Records.Contains(type.Element)
            && MayHoldRecords(type.Kind)
            && (type.Key is null || ValueCollectionType.KeyTypes.Contains(type.Key))
        )
        {
            return new QueryParameter(name, type.Name, string.Empty)
            {
                EntityTypeLocation = places.Element,
                Record = type.Element,
                RecordCollection = type.Kind,
                RecordKey = type.Key,
            };
        }

        var key = type.Key is { } keyName ? _moduleNames.CSharpOf(keyName) : null;
        var element = _moduleNames.CSharpOf(type.Element);

        if (key is not null || element is not null)
        {
            RefuseInCollection(key, places.Key);
            RefuseInCollection(element, places.Element);
        }
        else if (
            type.Key is { } keyType
            && !AcceptedTypes.At(TypePlace.ParameterKey).Values.Contains(keyType)
        )
        {
            Unusable(
                keyType,
                "a key",
                name,
                AcceptedTypes.At(TypePlace.ParameterKey).Values,
                places.Key
            );
        }
        else if (!AcceptedTypes.At(TypePlace.ParameterElement).Values.Contains(type.Element))
        {
            var role = type.IsMap ? "a value" : "an element";

            Unusable(
                type.Element,
                role,
                name,
                AcceptedTypes.At(TypePlace.ParameterElement).Values,
                places.Element
            );
        }
        else
        {
            return new QueryParameter(name, type.Name, type.ClrType);
        }

        return new QueryParameter(name, type.Name, string.Empty);
    }

    // A Bag of a record has no table (048). A completion is told the same.
    private static bool MayHoldRecords(ReferenceKind kind) => kind != ReferenceKind.Bag;

    private string TypeNamed(string written) =>
        ResolveOrAbandon(written) is AliasMeaning.OfType alias ? alias.Type : written;

    private void Report(
        LocationInfo location,
        DiagnosticDescriptor descriptor,
        params string[] args
    ) => _diagnostics.Add(new(descriptor, location, new EquatableArray<string>(args)));

    // Each side of a map is said, as it is of a member.
    private void RefuseInCollection(CSharpType? type, LocationInfo location)
    {
        if (type is not null)
        {
            Report(location, DiagnosticDescriptors.CSharpTypeInCollection, type.Scalar, type.Base);
        }
    }

    private void Unusable(
        string written,
        string role,
        string parameter,
        IEnumerable<string> accepted,
        LocationInfo location
    ) =>
        Report(
            location,
            DiagnosticDescriptors.UnusableCollectionValueType,
            written,
            role,
            parameter,
            string.Empty,
            string.Join(", ", accepted)
        );

    private QueryParameter ValueParameter(
        string name,
        string dslType,
        LocationInfo typeLocation,
        bool isList,
        string? written = null
    )
    {
        // A scalar that is refused gives up the unit, as a broken alias does, whatever else has its name.
        _isAbandoned |= _moduleNames.RefusedScalars.Contains(dslType);

        // A scalar is a parameter type, and the parameter is then of its base: with '@csharp', of the user's type (045).
        var scalar = _moduleNames.ScalarNamed(dslType);
        var converted = scalar?.CSharp;
        dslType = scalar?.Base ?? dslType;
        var clrType = TypeMap.TryMap(dslType, out var mapped) ? mapped : string.Empty;

        if (ReportsAmbiguousType(dslType, name, typeLocation))
        {
            return new QueryParameter(name, dslType, clrType, isList);
        }

        // The name of a record, which the rules of the unit give its C# record (048).
        var isRecord = clrType.Length == 0 && _moduleNames.Records.Contains(dslType);

        var isEntity = !isRecord && clrType.Length == 0 && _moduleNames.Entities.Contains(dslType);

        // A list parameter holds only values.
        if (isEntity && isList)
        {
            Report(
                typeLocation,
                DiagnosticDescriptors.ListParameterOfEntity,
                name,
                dslType,
                written is null || written == dslType ? string.Empty : $", written '{written}'"
            );

            return new QueryParameter(name, dslType, string.Empty, isList);
        }

        // The name of an entity, which the rules of the unit look for.
        if (isRecord || isEntity)
        {
            return new QueryParameter(name, dslType, clrType, isList)
            {
                EntityTypeLocation = typeLocation,
                Record = isRecord ? dslType : null,
            };
        }

        if (clrType.Length == 0)
        {
            Error(
                $"unknown parameter type '{written ?? dslType}'; the value types are {TypeMap.ValueTypes}"
            );
        }

        clrType = converted?.TypeName ?? clrType;

        if (isList)
        {
            clrType = $"global::System.Collections.Generic.IReadOnlyList<{clrType}>";
        }

        return new QueryParameter(name, dslType, clrType, isList)
        {
            CSharp = converted,
            Scalar = scalar?.Name,
        };
    }

    // A type that several other modules declare under one name, which types nothing until the module is written (049).
    private bool ReportsAmbiguousType(string written, string parameter, LocationInfo location)
    {
        var ambiguous = _moduleNames.AmbiguousTypes.FirstOrDefault(x => x.Written == written);

        if (ambiguous is null)
        {
            return false;
        }

        _diagnostics.Add(
            AmbiguousName.ToldOfType(location, parameter, ambiguous.Written, ambiguous.Modules)
        );

        return true;
    }

    // What a type name means. A broken alias gives up the unit.
    private AliasMeaning ResolveOrAbandon(string written)
    {
        var meaning = _moduleNames.Resolve(written);
        _isAbandoned |= meaning is AliasMeaning.Broken;

        return meaning;
    }

    // The entity that a unit names, through an alias of it, with what is written and where.
    private NameSegment EntityNamed(Token written)
    {
        var location = LocationOf(written);
        _said?.Type(written);

        return ResolveOrAbandon(written.Text) is AliasMeaning.OfType { IsEntity: true } alias
            ? new NameSegment(alias.Type, location) { AliasName = written.Text }
            : new NameSegment(written.Text, location);
    }

    // The generated method declares the parameters as written, so what C# cannot declare is refused here.
    private void CheckDeclarations(List<Token> declarations)
    {
        var defaultSeen = false;

        for (var i = 0; i < _declared.Count; i++)
        {
            var parameter = _declared[i];

            if (ReservedName(parameter.Name) is { } reason)
            {
                ReportName(declarations[i], parameter.Name, reason);
            }

            if (defaultSeen && parameter.Default is null)
            {
                _diagnostics.Add(
                    Located(
                        DiagnosticDescriptors.RequiredAfterDefault,
                        declarations[i],
                        parameter.Name
                    )
                );
            }

            defaultSeen |= parameter.Default is not null;
        }
    }

    private void ReportName(Token token, string name, string reason) =>
        _diagnostics.Add(Located(DiagnosticDescriptors.UnusableName, token, name, reason));

    // where := expression ('when' name ('&&' name)*)? (016 FR-001, FR-012)
    // Returns false after reporting why there is no clause.
    private bool ParseWherePredicate(List<WhereClause> filters)
    {
        var first = _pos;
        var condition = ParseExpression(place: new() { MayBeGuarded = !_isInMutation });

        if (condition is null)
        {
            return false;
        }

        var text = TextBetween(first, _pos - 1);
        var guards = new List<ParameterExpression>();

        ExpectClauseLeftOut("when");

        if (ConsumeKeyword("when") && !ParseGuards(guards))
        {
            return false;
        }

        // 'when' may go on, so no parameter of the clause that may be missing is left out of it yet.
        if (guards.Count > 0 && Current.Kind == TokenKind.EndOfFile)
        {
            _end = CutShortEnd.WhenMayFollow(_tokens[first].Start);
        }

        filters.Add(
            new WhereClause(condition, new EquatableArray<ParameterExpression>([.. guards]), text)
        );

        return true;
    }

    // page := ('skip' | 'take') (integer | name) ('when' …)? (016 FR-014). The current token is the keyword.
    // Returns null after reporting why there is no clause.
    private PageBound? ParsePageBound(bool allowWhen = true)
    {
        var keyword = Current.Text;
        var location = LocationOf(Current);
        _pos++;

        CursorHere?.Takes(
            new ExpectedValue(
                new CursorScope(
                    [],
                    [
                        .. _cursor!.CurrentScope.Parameters.Where(p =>
                            GoodbType.From(p.DslType).IsInteger
                        ),
                    ],
                    []
                ),
                OpensQuery: false
            )
            {
                IsParameterOnly = true,
                // A page takes an integer or a parameter, and calls nothing.
                IsNameOnly = true,
            }
        );

        if (ParsePageValue(keyword) is not var (parameter, literal))
        {
            return null;
        }

        var guards = new List<ParameterExpression>();

        if (allowWhen)
        {
            ExpectClauseLeftOut("when");
        }

        if (allowWhen && ConsumeKeyword("when") && !ParseGuards(guards))
        {
            return null;
        }

        if (Current.Kind == TokenKind.EndOfFile)
        {
            _end = CutShortEnd.WhenMayFollow(location.TextSpan.Start);
        }

        return new PageBound(
            parameter,
            literal,
            new EquatableArray<ParameterExpression>([.. guards]),
            location
        );
    }

    // The integer or the parameter of a 'skip' or 'take', or null after reporting why there is none.
    private (ParameterExpression? Parameter, int Literal)? ParsePageValue(string keyword)
    {
        if (Current.Text == "-" && Peek().IsNumber)
        {
            ReportNegativePageBound(keyword);
            return null;
        }

        if (StartsName())
        {
            var parameter = new ParameterExpression(Current.Text, LocationOf(Current));
            _said?.Use(Current);
            _pos++;
            return (parameter, 0);
        }

        if (
            Current.IsNumber
            && int.TryParse(
                Current.Text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var literal
            )
        )
        {
            _pos++;
            return (null, literal);
        }

        Error($"'{keyword}' takes an integer or a parameter, but found '{Describe(Current)}'");
        return null;
    }

    private void ReportNegativePageBound(string keyword)
    {
        var sign = LocationOf(Current);
        var span = TextSpan.FromBounds(sign.TextSpan.Start, LocationOf(Peek()).TextSpan.End);

        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.NegativePageBound,
                sign with
                {
                    TextSpan = span,
                },
                new EquatableArray<string>([keyword])
            )
        );
    }

    // Whether the '(' at 'position' follows the 'name =' of a member (not a 'let'), or directly follows 'select' without 'from'.
    private bool IsValueOfAMember(int position) =>
        (
            position > 2
            && _tokens[position - 1].Kind == TokenKind.Equals
            && _tokens[position - 3].Text != "let"
        )
        || (
            _withoutFrom
            && _parentheses == 0
            && position > 0
            && _tokens[position - 1].Text == "select"
        );

    // Whether the word where a value is expected names one; it may be no parameter, which the scope then reports.
    private bool StartsName() =>
        Current.Kind == TokenKind.Identifier
        && Peek().Kind != TokenKind.Dot
        && Current.Text is not ("true" or "false" or "null")
        && (_parameterNames.Contains(Current.Text) || !ClauseWords.Contains(Current.Text));

    private bool ParseGuards(List<ParameterExpression> guards)
    {
        RefuseWhenInQueryOfWrite();

        do
        {
            CursorHere?.Takes(
                new ExpectedValue(
                    new CursorScope(
                        [],
                        [
                            .. _cursor!.CurrentScope.Parameters.Where(p =>
                                p.MayBeMissing && !_isInMutation
                            ),
                        ],
                        []
                    ),
                    OpensQuery: false
                )
                {
                    IsParameterOnly = true,
                }
            );

            if (!StartsName())
            {
                Error(
                    $"'when' takes one parameter, or several joined by '&&', but found '{Describe(Current)}'"
                );

                return false;
            }

            guards.Add(new ParameterExpression(Current.Text, LocationOf(Current)));
            _said?.Use(Current);
            _pos++;
        } while (ConsumeToken(TokenKind.AmpAmp));

        if (Current.Kind == TokenKind.PipePipe)
        {
            Error("'when' takes one parameter, or several joined by '&&'");
            return false;
        }

        return true;
    }

    private bool ConsumeToken(TokenKind kind)
    {
        if (Current.Kind != kind)
        {
            return false;
        }

        _pos++;
        return true;
    }

    // The tokens from 'first' to 'last' on one line, for a message that the user may paste from. Each is as the source has
    // it, so a text is whole, and what stands between two of them, spaces or comments, is one space.
    private string TextBetween(int first, int last)
    {
        var text = new StringBuilder();

        for (var i = first; i <= last; i++)
        {
            if (i > first && _tokens[i].Start > _tokens[i - 1].End)
            {
                text.Append(' ');
            }

            text.Append(_source, _tokens[i].Start, _tokens[i].Length);
        }

        return text.ToString();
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

    // member-path := alias '.' IDENT ('.' IDENT)* — returns the segments after the alias (the last is the
    // terminal column; any preceding segments are to-one references to navigate). 009 P-B.
    private List<string>? ParseMemberPath(string subjectAlias)
    {
        if (Current.Kind == TokenKind.Dot)
        {
            Removed(
                "leading-dot members ('.field') were removed; use alias-qualified members like 'u.field'"
            );
            return null;
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error($"expected an alias-qualified member but found '{Describe(Current)}'");
            return null;
        }

        var first = Current.Text;

        if (Peek().Kind != TokenKind.Dot)
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.UnqualifiedMember, Current, first, subjectAlias)
            );
            _pos++;
            return null;
        }

        var aliasToken = Current;
        _pos++; // alias

        var segments = new List<string>();
        while (Current.Kind == TokenKind.Dot)
        {
            _pos++; // '.'
            if (Current.Kind != TokenKind.Identifier)
            {
                Error("expected a member name after '.'");
                return null;
            }

            segments.Add(Current.Text);
            _pos++;
        }

        if (first != subjectAlias)
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.UndeclaredAlias, aliasToken, first, string.Empty)
            );
            return null;
        }

        if (segments.Count > ExpressionParser.MaxPathMembers)
        {
            Error(
                $"a member path has at most {ExpressionParser.MaxPathMembers} members after the alias"
            );

            return null;
        }

        return segments;
    }

    // member := alias '.' IDENT. Validates the alias matches the subject's declared alias.
    private string? ParseMemberRef(string subjectAlias)
    {
        // Removed 002 form: leading-dot member (`.email`).
        if (Current.Kind == TokenKind.Dot)
        {
            Removed(
                "leading-dot members ('.field') were removed; use alias-qualified members like 'u.field'"
            );
            return null;
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error($"expected an alias-qualified member but found '{Describe(Current)}'");
            return null;
        }

        var first = Current.Text;

        if (IsAtMemberOf(subjectAlias))
        {
            _cursor?.Takes(
                new ExpectedRowMember(
                    _cursor.CurrentScope,
                    subjectAlias,
                    RowMemberUse.Selection,
                    IsQualified: true,
                    []
                )
            );
        }

        // Unqualified member: `email` without `.column` after it.
        if (Peek().Kind != TokenKind.Dot)
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.UnqualifiedMember, Current, first, subjectAlias)
            );
            _pos++;
            return null;
        }

        if (first == subjectAlias)
        {
            _said?.Use(Current, _names);
        }

        _pos++; // alias
        _pos++; // '.'

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a member name after '.'");
            return null;
        }

        var member = Current.Text;

        if (first == subjectAlias)
        {
            _said?.MemberAfter(first, Current, _names);
        }

        _pos++;

        if (first != subjectAlias)
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.UndeclaredAlias, Current, first, string.Empty)
            );
            return null;
        }

        return member;
    }

    // The cursor in a list of members of the row: what is asked of it is recorded, and the list is read on past the item
    // that it is part of, so that the members written after it are known too.
    private bool ExpectsRowMember(
        string alias,
        RowMemberUse use,
        ICollection<string>? written,
        IReadOnlyList<string>? overwritten = null,
        IReadOnlyList<string>? key = null
    )
    {
        if (_cursor is not { IsClosed: false })
        {
            return false;
        }

        var isQualified = IsAtMemberOf(alias);

        if (!IsAtCursor && !isQualified)
        {
            return false;
        }

        _cursor.Takes(
            new ExpectedRowMember(_cursor.CurrentScope, alias, use, isQualified, written!)
            {
                Overwritten = overwritten,
                Key = key ?? [],
                IsOfView = _viewName is not null,
            }
        );

        _pos += isQualified ? 3 : 1;
        SkipRestOfItem(alias);

        return true;
    }

    // The names that a list has, which only a completion asks for.
    private HashSet<string>? WrittenSoFar() =>
        _cursor is null ? null : new HashSet<string>(System.StringComparer.Ordinal);

    // What is left of an item of a list: up to the next one, which the alias of the row begins, or to the end of the list.
    private void SkipRestOfItem(string alias)
    {
        var depth = 0;

        while (Current.Kind != TokenKind.EndOfFile)
        {
            if (Current.Kind is TokenKind.LeftBrace or TokenKind.LeftParen)
            {
                depth++;
            }
            else if (Current.Kind is TokenKind.RightBrace or TokenKind.RightParen)
            {
                if (depth == 0)
                {
                    return;
                }

                depth--;
            }
            else if (depth == 0 && Current.Kind is TokenKind.Comma or TokenKind.Semicolon)
            {
                _pos++;

                return;
            }
            else if (depth == 0 && _pos > 0 && ItemEnd.IsNewLine(_tokens[_pos - 1], Current))
            {
                return;
            }
            else if (
                depth == 0
                && (IsKeyword(alias) || IsKeyword("overwrite"))
                && Peek().Kind is TokenKind.Dot or TokenKind.Identifier
            )
            {
                return;
            }

            _pos++;
        }
    }

    // order by := 'order' 'by' term (',' term)* ; term := member ('ascending'|'descending')? ('after' value)?
    private void ParseOrderBy(List<OrderTerm> terms, bool takesPosition = false)
    {
        if (!ExpectKeyword("by"))
        {
            return;
        }

        while (true)
        {
            var key = ParseExpression(place: new() { VariesByRow = true });

            if (key is null)
            {
                break;
            }

            ExpectAtCursor("ascending", "descending");
            var descending = IsKeyword("descending");

            if (descending || IsKeyword("ascending"))
            {
                _pos++;
            }
            else if (IsKeyword("asc") || IsKeyword("desc"))
            {
                Removed($"'{Current.Text}' was replaced; write '{Current.Text}ending'");
                _pos++;
            }

            if (takesPosition)
            {
                ExpectAtCursor(AfterWord);
            }

            var after = (Expression?)null;

            if (IsKeyword(AfterWord) && !ParseAfter(takesPosition, out after))
            {
                break;
            }

            terms.Add(new OrderTerm(key, descending) { After = after });

            if (after is not null && IsKeyword("when") && RefuseWhenBeforeAnotherKey())
            {
                break;
            }

            if (Current.Kind == TokenKind.Comma)
            {
                _pos++;
                continue;
            }

            break;
        }
    }

    // select := alias  |  alias '{' shape-node* '}'  |  '{' member (','? member)* '}'  |  value, in parentheses
    // (the middle form is the 009 root-object shape; commas optional; newline-separated)
    private SelectModel? ParseSelect(
        string alias,
        bool isNested,
        bool isOne,
        GroupClause? group,
        RowMemberUse projects
    )
    {
        var whole = new SelectModel(new EquatableArray<SelectedMember>([]));

        // The result of the query is its row; a query in parentheses selects any value.
        if (isNested)
        {
            CursorHere?.Takes(
                new ExpectedValue(_cursor!.CurrentScope, OpensQuery: false)
                {
                    AllowsAggregates = true,
                    StartsPath = Peek().Kind is TokenKind.Dot or TokenKind.QuestionDot,
                }
            );
        }
        else if (group is null && IsAtCursor)
        {
            ExpectNameAlone(alias);
        }

        // 009 US1: root-object shape — `select alias { … }` (alias immediately before a brace).
        if (Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.LeftBrace)
        {
            var selectedAlias = Current.Text;
            var selectedToken = Current;
            _said?.Use(Current, _names);
            _pos++; // alias

            if (group is not null)
            {
                ReportInvalidGroupScope(
                    LocationOf(selectedToken),
                    $"after 'group … into {group.Alias}', select the group's keys and aggregates in 'select {{ … }}'"
                );

                return null;
            }

            if (selectedAlias != alias)
            {
                _diagnostics.Add(
                    Located(
                        DiagnosticDescriptors.UndeclaredAlias,
                        _tokens[_pos - 1],
                        selectedAlias,
                        string.Empty
                    )
                );

                return null;
            }

            return ParseShapeBlock(depth: 1, _cursor is null ? [] : [alias]) is { } nodes
                ? whole with
                {
                    Shape = new SelectShape(new EquatableArray<ShapeNode>([.. nodes])),
                }
                : null;
        }

        if (Current.Kind == TokenKind.LeftBrace)
        {
            return group is not null || IsComposition(alias)
                ? ParseComposition()
                : ParseProjection(alias, projects);
        }

        if (isNested)
        {
            if (ParseExpression() is not { } value)
            {
                return null;
            }

            if (value is NameExpression { Segments.Count: 1 } single)
            {
                _said?.Use(single.Segments[0].Text, single.Segments[0].Location, _names);
            }

            return
                group is null
                && value is NameExpression { Segments.Count: 1 } name
                && name.Segments[0].Text == alias
                ? whole
                : whole with
                {
                    Value = value,
                };
        }

        if (isOne && group is null && IsMemberAlone(alias))
        {
            return ParseSelectedMember(alias) is { } member
                ? whole with
                {
                    Projection = new EquatableArray<SelectedMember>([member]),
                    IsMemberAlone = true,
                }
                : null;
        }

        if (
            Current.Kind == TokenKind.Identifier
            && Peek().Kind is TokenKind.Dot or TokenKind.QuestionDot or TokenKind.LeftParen
        )
        {
            ReportValueAlone();
            return null;
        }

        // `select alias` → full entity.
        if (Current.Kind == TokenKind.Identifier)
        {
            var selected = Current.Text;
            var selectedToken = Current;
            _said?.Use(Current, _names);
            _pos++;

            if (group is not null)
            {
                var isPreGroup =
                    _names.Find(group.Alias)?.PreGroupNames?.Any(x => x.Text == selected) == true;

                var message =
                    selected == group.Alias
                        ? $"cannot select group '{group.Alias}' itself; select its keys and aggregates in 'select {{ … }}'"
                    : isPreGroup
                        ? $"'{selected}' was before 'group'; select keys of '{group.Alias}' and aggregates over '{group.Alias}' in 'select {{ … }}'"
                    : $"after 'group … into {group.Alias}', select keys of '{group.Alias}' and aggregates over '{group.Alias}' in 'select {{ … }}'";

                ReportInvalidGroupScope(LocationOf(selectedToken), message);

                return null;
            }

            if (selected != alias)
            {
                ReportNotTheRow(_tokens[_pos - 1], alias);
                return null;
            }

            return whole;
        }

        Error(
            $"expected an alias or a '{{ … }}' projection after 'select' but found '{Describe(Current)}'"
        );

        return null;
    }

    // A list of members of the row alone is a projection; anything else composes a result of named values.
    private bool IsComposition(string alias)
    {
        var depth = 0;

        for (var i = _pos; _tokens[i].Kind != TokenKind.EndOfFile; i++)
        {
            var token = _tokens[i];

            switch (token.Kind)
            {
                case TokenKind.LeftBrace or TokenKind.LeftParen:
                    depth++;
                    break;
                case TokenKind.RightBrace or TokenKind.RightParen when --depth == 0:
                    return false;
                case TokenKind.Equals or TokenKind.QuestionDot when depth == 1:
                    return true;
                case TokenKind.Identifier when depth == 1 && StartsMember(i):
                    var next = _tokens[i + 1].Kind;

                    if (token.Text != alias && _names.IsLet(token.Text))
                    {
                        return true;
                    }

                    if (next == TokenKind.Dot && token.Text != alias && _names.IsRow(token.Text))
                    {
                        return true;
                    }

                    if (
                        next == TokenKind.Dot
                        && _tokens[System.Math.Min(i + 3, _tokens.Count - 1)].Kind == TokenKind.Dot
                    )
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }

    private bool StartsMember(int index) => _tokens[index - 1].Kind != TokenKind.Dot;

    // composition := '{' (name '=' value | path) (',' …)* '}' ; a path is named by its last part, as in C#.
    private SelectModel? ParseComposition()
    {
        _pos++; // '{'
        var members = new List<CompositionMember>();
        var names = NamesOfItems();

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            // A member without a name is a path, which starts with the name of a row or of a value that 'let' names.
            CursorHere?.Takes(
                new ExpectedValue(
                    _cursor!.CurrentScope with
                    {
                        Parameters = [],
                        Bindings = [],
                    },
                    OpensQuery: false
                )
                {
                    IsNameOnly = true,
                    StartsPath = Peek().Kind is TokenKind.Dot or TokenKind.QuestionDot,
                    Taken = names ?? [],
                }
            );

            if (Current.Kind != TokenKind.Identifier)
            {
                Error($"expected a composition member name but found '{Describe(Current)}'");
                return null;
            }

            var isNamed = Peek().Kind == TokenKind.Equals;
            var name = Current.Text;
            var location = LocationOf(Current);
            var start = Current;

            if (isNamed)
            {
                _said?.Declare(start, NameKind.ResultMember);
                _pos += 2;
            }

            var read = isNamed
                ? ParseNullMember() ?? ParseExpression()
                : ParseExpression(place: new() { TakenNames = names ?? [] });

            if (read is not { } value)
            {
                return null;
            }

            if (!isNamed)
            {
                if (value is not NameExpression path)
                {
                    _diagnostics.Add(
                        Located(
                            DiagnosticDescriptors.SyntaxError,
                            start,
                            "a computed member is named, as in 'total = …'"
                        )
                    );

                    return null;
                }

                value = path.NamedByItself();
                name = path.Segments[path.Segments.Count - 1].Text;
                location = path.Segments[path.Segments.Count - 1].Location;
            }

            var member = new CompositionMember(name, value, location);

            if (isNamed && StartsItemShape(value))
            {
                var node = new ShapeNode(name, false, new([]), location, value);

                if (ParseItemShape(node, depth: 0) is not { } shaped)
                {
                    return null;
                }

                member = member with { Shape = shaped };
            }

            members.Add(member);
            EndUnitBlockItem();
        }

        if (!Expect(TokenKind.RightBrace, "'}' to close the composition"))
        {
            return null;
        }

        return new SelectModel(
            new EquatableArray<SelectedMember>([]),
            Composition: new FreeComposition(new EquatableArray<CompositionMember>([.. members]))
        );
    }

    private SelectModel? ParseProjection(string alias, RowMemberUse use)
    {
        _pos++; // '{'
        var projection = new List<SelectedMember>();

        var written = WrittenSoFar();

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            if (ExpectsRowMember(alias, use, written))
            {
                continue;
            }

            if (ParseSelectedMember(alias) is not { } member)
            {
                return null;
            }

            written?.Add(member.Name);
            projection.Add(member);
            EndUnitBlockItem();
        }

        // An empty projection would be told apart from the row by nothing, and select every column.
        if (projection.Count == 0 && Current.Kind == TokenKind.RightBrace)
        {
            Error(
                $"a projection needs at least one member between '{{' and '}}'; name the members or write 'select {alias}'"
            );

            return null;
        }

        return Expect(TokenKind.RightBrace, "'}' to close the projection")
            ? new SelectModel(new EquatableArray<SelectedMember>([.. projection]))
            : null;
    }

    // 'select u.email', which a query in parentheses writes and a query of its own does not.
    private void ReportValueAlone()
    {
        var start = Current;
        var select = _tokens[_pos - 1].Text switch
        {
            "distinct" => "select distinct",
            OneWord => "select one",
            _ => "select",
        };

        if (ParseExpression() is not { } value)
        {
            return;
        }

        var member = value is NameExpression name ? name.Path : "name = …";

        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.SyntaxError,
                start,
                $"a query selects the row or a record, not a value alone; write '{select} {{ {member} }}'"
            )
        );
    }

    // 'u.email' and no longer path, which is a value of another row.
    private bool IsMemberAlone(string alias) =>
        Current.Kind == TokenKind.Identifier
        && Current.Text == alias
        && Peek().Kind == TokenKind.Dot
        && PeekAt(2).Kind is TokenKind.Identifier or TokenKind.Cursor
        && PeekAt(3).Kind
            is TokenKind.Identifier
                or TokenKind.RightBrace
                or TokenKind.Semicolon
                or TokenKind.EndOfFile;

    // A name alone where the row is expected may be a member without its alias.
    private void ReportNotTheRow(Token token, string alias) =>
        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.UndeclaredAlias,
                token,
                token.Text,
                $"; write '{alias}' for the row, or '{alias}.{token.Text}' for a member"
            )
        );

    // shape-block := '{' shape-node (','? shape-node)* '}' ; shape-node := IDENT | IDENT ':' shape-block
    // (009 US1; bare field/reference names — resolved against the node's entity by the validator/emitter).
    // Whether what the query being read builds is in the result: in parentheses, only where a member holds it (ORM401).
    private bool IsHeldByResultOrMember => _parentheses == 0 || _isMemberQuery;

    private List<ShapeNode>? ParseShapeBlock(int depth, IReadOnlyList<string> path)
    {
        if (depth > MaxNesting)
        {
            Error($"a shape is nested at most {MaxNesting} deep");

            return null;
        }

        if (!Expect(TokenKind.LeftBrace, "'{' to open the shape"))
        {
            return null;
        }

        var nodes = new List<ShapeNode>();
        var written = WrittenSoFar();

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            if (IsAtCursor && _cursor is { IsClosed: false })
            {
                _cursor.Takes(
                    ShapeMemberExpected(path, written!) with
                    {
                        IsOpened = Peek().Kind is TokenKind.Colon or TokenKind.LeftBrace,
                    }
                );

                _pos++;
                SkipComma();

                continue;
            }

            if (Current.Kind != TokenKind.Identifier)
            {
                Error(
                    $"expected a field or reference name in the shape but found '{Describe(Current)}'"
                );
                return null;
            }

            var name = Current.Text;
            var location = LocationOf(Current);
            var nameToken = Current;
            written?.Add(name);
            _pos++;

            if (_inQuery && Current.Kind == TokenKind.Equals)
            {
                _said?.Declare(nameToken, NameKind.ResultMember);
                _pos++;

                if (ParseExpression() is not { } value)
                {
                    return null;
                }

                var computed = new ShapeNode(name, false, new([]), location, value);

                if (!StartsItemShape(value))
                {
                    nodes.Add(computed);
                }
                else if (ParseItemShape(computed, depth) is { } shaped)
                {
                    nodes.Add(shaped);
                }
                else
                {
                    return null;
                }
            }
            else if (Current.Kind == TokenKind.Colon)
            {
                _pos++; // ':'

                if (Current.Kind == TokenKind.Identifier)
                {
                    if (ParseShapeMember(name, location, path) is not { } alone)
                    {
                        return null;
                    }

                    if (ParseShapeTarget(alone) is not { } built)
                    {
                        return null;
                    }

                    nodes.Add(built);
                    EndUnitBlockItem();

                    continue;
                }

                CursorHere?.Takes(ShapeMemberExpected([.. path, name], []) with { IsAlone = true });

                var children = ParseShapeBlock(depth + 1, PathInto(path, name));
                if (children is null)
                {
                    return null;
                }

                var nested = new EquatableArray<ShapeNode>([.. children]);

                if (IsHeldByResultOrMember)
                {
                    ExpectAtCursor("into");
                }

                if (ParseShapeTarget(new ShapeNode(name, true, nested, location)) is not { } node)
                {
                    return null;
                }

                nodes.Add(node);
            }
            else
            {
                nodes.Add(new ShapeNode(name, false, new EquatableArray<ShapeNode>([]), location));
            }

            EndUnitBlockItem();
        }

        if (nodes.Count == 0)
        {
            Error("a shape needs at least one member between '{' and '}'");
            return null;
        }

        return Expect(TokenKind.RightBrace, "'}' to close the shape") ? nodes : null;
    }

    // 'name = map[key] { … }' (047), where the item may be named by a 'let' first.
    private bool StartsItemShape(Expression value) =>
        Current.Kind == TokenKind.LeftBrace
        && value is ItemExpression or NameExpression { Segments.Count: 1 };

    private ShapeNode? ParseItemShape(ShapeNode item, int depth)
    {
        // What a completion expects in the block is read from the value that the shape is of.
        var outer = _shapeItem;
        _shapeItem = _cursor is null ? null : item.Value;
        var children = ParseShapeBlock(depth + 1, []);
        _shapeItem = outer;

        if (children is null)
        {
            return null;
        }

        var shaped = item with { IsRef = true, Children = new([.. children]) };

        return ParseShapeTarget(shaped);
    }

    // shape-node := IDENT ':' IDENT ('.' IDENT)* ; one member of the elements of a collection (034).
    private ShapeNode? ParseShapeMember(
        string collection,
        LocationInfo location,
        IReadOnlyList<string> holders
    )
    {
        var path = new List<string>();
        // Only what is asked for names looks at them: a build keeps none.
        var places = _said is null ? null : new List<LocationInfo>();

        do
        {
            CursorHere?.Takes(
                ShapeMemberExpected([.. holders, collection, .. path], []) with
                {
                    IsAlone = true,
                }
            );

            if (Current.Kind != TokenKind.Identifier)
            {
                Error($"expected a member name but found '{Describe(Current)}'");

                return null;
            }

            path.Add(Current.Text);
            places?.Add(LocationOf(Current));
            _pos++;
        } while (SkipDot());

        return new ShapeNode(collection, true, new EquatableArray<ShapeNode>([]), location)
        {
            Member = new EquatableArray<string>([.. path]),
            MemberLocations = new EquatableArray<LocationInfo>([.. places ?? []]),
        };
    }

    // Asked at the cursor alone, with what the query around says of it.
    private ExpectedShapeMember ShapeMemberExpected(
        IReadOnlyList<string> path,
        ICollection<string> written
    ) =>
        new(_cursor!.CurrentScope, path, written)
        {
            Item = _shapeItem,
            IsOfElements = _parentheses > 0,
        };

    // Only a completion reads where a shape stands.
    private IReadOnlyList<string> PathInto(IReadOnlyList<string> path, string member) =>
        _cursor is null ? [] : [.. path, member];

    // The 'into Type' of a node (046). Without a name on its line after it, 'into' is the next member, as before.
    private ShapeNode? ParseShapeTarget(ShapeNode node)
    {
        // The word being written after 'into' is the name of the type, and no member.
        if (
            !IsKeyword("into")
            || Peek().Kind is not (TokenKind.Identifier or TokenKind.Cursor)
            || (ItemEnd.IsNewLine(Current, Peek()) && Peek().Kind == TokenKind.Identifier)
        )
        {
            return node;
        }

        return ParseInto() is { } into ? node with { Into = into } : null;
    }

    private bool SkipDot()
    {
        if (Current.Kind != TokenKind.Dot)
        {
            return false;
        }

        _pos++;

        return true;
    }

    private void SkipComma()
    {
        if (Current.Kind is TokenKind.Semicolon or TokenKind.Comma)
        {
            _pos++;
        }
    }

    // Ends an item inside a unit's '{ … }' block (shape, projection, composition, returning, or assignment) (090):
    // accepts ';', a new line, or '}'; refuses ',' (ORM656) and two items on one line without ';' (ORM655).
    private void EndUnitBlockItem()
    {
        switch (ItemEnd.After(_tokens, _pos, refusesComma: true))
        {
            case AfterItem.Semicolon:
                _pos++;

                break;
            case AfterItem.Comma:
                _diagnostics.Add(ItemEnd.Comma(_filePath, Current));
                _pos++;

                break;
            case AfterItem.Cursor:
                // No item begins on the line of the one before it, so nothing but what goes on with that one is offered.
                _cursor?.Takes(new ExpectedWords([]));

                break;
            case AfterItem.SameLine when Current.Kind == TokenKind.Identifier:
                _diagnostics.Add(ItemEnd.MissingSeparator(_filePath, _tokens[_pos - 1], Current));

                break;
        }
    }

    // Apart from what reads it, which would make the closure of the lambda in every build.
    private void ExpectNameAlone(string alias)
    {
        var scope = _cursor!.CurrentScope;

        _cursor.Takes(
            new ExpectedValue(
                scope with
                {
                    Names = [.. scope.Names.Where(x => x.Text == alias)],
                    Parameters = [],
                    Bindings = [],
                },
                OpensQuery: false
            )
            {
                IsNameOnly = true,
            }
        );
    }

    // returning := alias | '{' member (','? member)* '}' | alias '.' member  (mirrors select + a scalar form)
    private ReturningShape? ParseReturning(string alias, bool mayGiveNoRow)
    {
        if (IsAtCursor)
        {
            ExpectNameAlone(alias);
        }

        if (Current.Kind == TokenKind.LeftBrace)
        {
            _pos++; // '{'
            var members = new List<SelectedMember>();
            var written = WrittenSoFar();
            RefusedValue? refused = null;

            while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
            {
                if (ExpectsRowMember(alias, RowMemberUse.Selection, written))
                {
                    continue;
                }

                if (RefusedValueHere() is { } form)
                {
                    if (ParseRefusedValue(form) is not { } value)
                    {
                        return null;
                    }

                    refused ??= value;
                    EndUnitBlockItem();

                    continue;
                }

                var member = ParseSelectedMember(alias);
                if (member is null)
                {
                    return null;
                }

                written?.Add(member.Name);
                members.Add(member);
                EndUnitBlockItem();
            }

            // An empty projection has no members; refuse it as select { } is refused.
            if (members.Count == 0 && refused is null && Current.Kind == TokenKind.RightBrace)
            {
                Error(
                    $"a returning projection needs at least one member between '{{' and '}}'; name the members or write 'returning {alias}'"
                );

                return null;
            }

            return Expect(TokenKind.RightBrace, "'}' to close the returning projection")
                ? new ReturningShape(
                    ReturningKind.Projection,
                    new EquatableArray<SelectedMember>([.. members])
                )
                {
                    RefusedValue = refused,
                }
                : null;
        }

        if (RefusedValueHere() is { } start)
        {
            return ParseRefusedValue(start) is { } alone
                ? new ReturningShape(ReturningKind.Projection, []) { RefusedValue = alone }
                : null;
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error(
                $"expected an alias or a '{{ … }}' projection after 'returning' but found '{Describe(Current)}'"
            );
            return null;
        }

        // `returning alias.member` → scalar; `returning alias` → full entity.
        if (Peek().Kind == TokenKind.Dot)
        {
            if (mayGiveNoRow && IsAtMemberOf(alias))
            {
                ExpectRequiredMember(alias);
            }

            var member = ParseSelectedMember(alias);
            return member is null
                ? null
                : new ReturningShape(
                    ReturningKind.Scalar,
                    new EquatableArray<SelectedMember>([member])
                );
        }

        var selected = Current.Text;
        _said?.Use(Current, _names);
        _pos++;
        if (selected != alias)
        {
            ReportNotTheRow(_tokens[_pos - 1], alias);
            return null;
        }

        return new ReturningShape(ReturningKind.Entity, new EquatableArray<SelectedMember>([]));
    }

    // Whether `alias.` is written and the cursor stands where its member goes.
    private bool IsAtMemberOf(string alias) =>
        Current.Kind == TokenKind.Identifier
        && Current.Text == alias
        && Peek().Kind == TokenKind.Dot
        && _tokens[System.Math.Min(_pos + 2, _tokens.Count - 1)].Kind == TokenKind.Cursor;

    // The value of an optional member alone could not be told from no row (ORM150).
    private void ExpectRequiredMember(string alias) =>
        _cursor?.Takes(
            new ExpectedRowMember(
                _cursor.CurrentScope,
                alias,
                RowMemberUse.LoneSelection,
                IsQualified: true,
                []
            )
        );

    // The member named by `alias.member`, placed where the member itself is written.
    private SelectedMember? ParseSelectedMember(string alias)
    {
        var location = LocationOf(_tokens[System.Math.Min(_pos + 2, _tokens.Count - 1)]);

        return ParseMemberRef(alias) is { } name ? new SelectedMember(name, location) : null;
    }

    // '{' (member '=' value)* '}' — assignments are alias-qualified; '=' is assignment.
    // Returns whether the list has every assignment of the block and the block was closed.
    private bool ParseAssignmentBlock(
        string alias,
        List<Assignment> assignments,
        RowMemberUse use,
        IReadOnlyList<string>? notAssigned = null
    )
    {
        if (!Expect(TokenKind.LeftBrace, "'{' to open the assignment block"))
        {
            return false;
        }

        var isWhole = true;
        var written = WrittenSoFar();
        written?.UnionWith(notAssigned ?? []);

        // An insert writes the key; only an update after a conflict keeps it from being written.
        var keyNotUpdated = use == RowMemberUse.ConflictUpdate ? notAssigned : null;

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            if (ExpectsRowMember(alias, use, written, key: keyNotUpdated))
            {
                isWhole = false;

                continue;
            }

            var overwrite = ParseOverwrite();

            var overwriting =
                use == RowMemberUse.Insert
                    ? RowMemberUse.Overwrite
                    : RowMemberUse.MisplacedOverwrite;

            if (overwrite is not null && ExpectsRowMember(alias, overwriting, written))
            {
                isWhole = false;

                continue;
            }

            // Removed 002 form: `column := value` (no alias, ':=' assignment).
            if (Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.Assign)
            {
                Removed("':=' assignment was removed; write 'alias.column = value'");
                return false;
            }

            var aliasToken = Current;
            var column = ParseMemberRef(alias);

            if (column is null)
            {
                return false;
            }

            var aliasLocation = LocationOf(aliasToken);
            _said?.Assigns(_tokens[_pos - 1]);
            var columnLocation = LocationOf(_tokens[_pos - 1]);

            var (partRead, partPath, partLocation, partIsWhole) = ParseAssignmentPartPath(
                alias,
                column,
                written,
                keyNotUpdated
            );

            if (!partRead)
            {
                return false;
            }

            isWhole &= partIsWhole;

            var writtenTarget =
                partPath.Count == 0 ? column : $"{column}.{string.Join(".", partPath)}";

            // The reference whose part is at the cursor is not written whole by that.
            if (partIsWhole || partPath.Count > 0)
            {
                written?.Add(writtenTarget);
            }

            if (Current.Kind == TokenKind.Assign)
            {
                Removed("':=' assignment was removed; write 'alias.column = value'");
                return false;
            }

            var (isKeyRead, key, hasChainedKeys) = ParseKeyOfItem();

            if (!isKeyRead)
            {
                return false;
            }

            if (ParseAssignmentOperator() is not var (operation, coalesces, location))
            {
                return false;
            }

            var takesNull = operation == AssignmentOperator.Replace && !coalesces && key is null;

            if (takesNull)
            {
                CursorHere?.Expects(new ExpectedNull(_cursor!.CurrentScope, alias, column));
            }

            var assignedTo = new AssignedMember(alias, column)
            {
                IsTakenAway = operation == AssignmentOperator.Subtract,
                WholeBy =
                    key is null && partPath.Count == 0 && !coalesces
                        ? operation
                        : (AssignmentOperator?)null,
                PartPath = partPath,
            };

            var value = coalesces
                ? ParseFallbackValue(
                    Member(alias, aliasLocation, column, columnLocation),
                    location,
                    assignedTo
                )
                : ParseValue(
                    takesNull && _cursor is not null
                        ? new ExpectedNull(_cursor.CurrentScope, alias, column)
                        : null,
                    assignedTo
                );

            isWhole &= value is not null;

            // A 'null' that was refused is not read again, as the member of the next assignment.
            if (value is null && IsKeyword("null"))
            {
                _pos++;
            }

            if (value is not null)
            {
                assignments.Add(
                    new Assignment(column, value, operation, location)
                    {
                        IsCoalescing = coalesces,
                        Key = key,
                        HasChainedKeys = hasChainedKeys,
                        Overwrite = overwrite,
                        ColumnLocation = columnLocation,
                        PartPath = partPath,
                        PartLocation = partLocation,
                    }
                );
            }

            EndUnitBlockItem();
        }

        return Expect(TokenKind.RightBrace, "'}' to close the assignment block") && isWhole;
    }

    // The dotted key part segments after 'alias.ref', as in 'b.room.code = code' (086).
    private (
        bool IsRead,
        EquatableArray<string> Path,
        LocationInfo? Location,
        bool IsWhole
    ) ParseAssignmentPartPath(
        string alias,
        string column,
        ICollection<string>? written,
        IReadOnlyList<string>? key
    )
    {
        var segments = new List<string>();
        var firstLocation = default(LocationInfo);
        var isWhole = true;

        while (Current.Kind == TokenKind.Dot)
        {
            _pos++;

            if (IsAtCursor)
            {
                if (segments.Count == 0)
                {
                    _cursor?.Takes(
                        new ExpectedReferenceAssignmentPart(
                            _cursor.CurrentScope,
                            alias,
                            column,
                            written ?? []
                        )
                        {
                            Key = key,
                        }
                    );
                }

                _pos++;
                isWhole = false;

                break;
            }

            if (Current.Kind != TokenKind.Identifier)
            {
                Error(
                    $"expected a key part name after '{alias}.{column}.' but found '{Describe(Current)}'"
                );

                return (false, default, null, false);
            }

            if (segments.Count == 0)
            {
                _said?.ReferencePartAfter(alias, column, Current, _names);
                _said?.Assigns(Current);
            }

            firstLocation ??= LocationOf(Current);
            segments.Add(Current.Text);
            _pos++;
        }

        return (true, new EquatableArray<string>([.. segments]), firstLocation, isWhole);
    }

    // The '[key]' of 'alias.map[key] = value': read when there is none, and not when it is written wrong.
    // Additional '[key]' segments (e.g. 'e.payload["a"]["b"] = "x"') are consumed so the translator can report ORM676.
    private (bool IsRead, CommandValue? Key, bool HasChainedKeys) ParseKeyOfItem()
    {
        if (Current.Kind != TokenKind.LeftBracket)
        {
            return (true, null, false);
        }

        // The key of an item is of the caller, so no query is read in it (112).
        var write = _write;
        _write = null;

        try
        {
            return ParseKeysInBrackets();
        }
        finally
        {
            _write = write;
        }
    }

    private (bool IsRead, CommandValue? Key, bool HasChainedKeys) ParseKeysInBrackets()
    {
        // The same reading as the item a query reads.
        var parser = NewExpressionParser();
        var written = parser.ParseItemKey();
        _pos = parser.Position;
        var key = ValueOf(written);

        if (key is null)
        {
            return (false, null, false);
        }

        var hasChainedKeys = false;

        while (Current.Kind == TokenKind.LeftBracket)
        {
            var chained = NewExpressionParser();
            var next = chained.ParseItemKey();
            _pos = chained.Position;

            if (next is null)
            {
                return (false, null, true);
            }

            hasChainedKeys = true;
        }

        return (true, key, hasChainedKeys);
    }

    // The word is read by where it is: before the alias of an assignment, so a member, a parameter and an alias may
    // have the name.
    private LocationInfo? ParseOverwrite()
    {
        if (
            !IsKeyword("overwrite") || Peek().Kind is not (TokenKind.Identifier or TokenKind.Cursor)
        )
        {
            return null;
        }

        var location = LocationOf(Current);
        _pos++;

        return location;
    }

    private Expression? ParseExpression(
        ExpectedNull? assignedNull = null,
        AssignedMember? assignedTo = null,
        NestedQueryRefusal? nestedQueryRefusal = null,
        ExpressionPlace? place = null
    )
    {
        var from = Current.Start;

        var parser = NewExpressionParser(assignedNull, assignedTo, nestedQueryRefusal, place);

        var expression = parser.Parse();
        _pos = parser.Position;
        NoteCutShort(expression, from);

        return expression;
    }

    // What the text ends right after may still be made part of a longer expression (036).
    private void NoteCutShort(Expression? expression, int from)
    {
        if (expression is not null && Current.Kind == TokenKind.EndOfFile)
        {
            _end = CutShortEnd.Of(expression, from);
        }
    }

    private ExpressionParser NewExpressionParser(
        ExpectedNull? assignedNull = null,
        AssignedMember? assignedTo = null,
        NestedQueryRefusal? nestedQueryRefusal = null,
        ExpressionPlace? place = null
    ) =>
        new(
            _filePath,
            _tokens,
            _pos,
            _diagnostics,
            DecodeText,
            _parameterNames,
            inCheck: false,
            _inQuery ? ParseSubquery : null,
            _inQuery ? _names : null,
            _nesting,
            _said,
            cursor: _cursor,
            qualifications: _qualifications,
            assignedNull: assignedNull,
            recordNames: _recordNames
        )
        {
            AssignedTo = assignedTo,
            IsTakenForParameter = IsTakenForParameter,
            Place = place ?? ExpressionPlace.Any,
            NestedQueryRefusal = nestedQueryRefusal,
            AggregateRefusalPlace =
                _inQuery ? null
                : _isOfAMigration ? "a migration"
                : "a 'mutation'",
            AggregateRefusalReason = _isOfAMigration
                ? AggregateRefusal.OutsideAQuery
                : AggregateRefusal.InAMutation,
            ParseQueryOfWrite = _write is not null && !_inQuery ? ParseQueryOfWrite : null,
            AggregatesOfWrite = _write is { } write && !_inQuery ? write.Aggregates : [],
            TypeNames = _moduleNames,
            TakesUnknownModules = _isOfAMigration && _viewName is not null,
            IsOfAMigration = _isOfAMigration,
            OnBrokenType = () => _isAbandoned = true,
            OnRemovedForm = () => _hasRemovedForms = true,
        };

    // 'member ??= value' is read as 'member = member ?? value' (078); the rest of the build asks how it was written only
    // to refuse it. A 'null' alone is kept, for the translator to refuse.
    private CommandValue? ParseFallbackValue(
        NameExpression member,
        LocationInfo location,
        AssignedMember assignedTo
    )
    {
        if (IsKeyword("null") && ValueEnd.IsAfter(_tokens, _pos))
        {
            return ParseValue(assignedNull: null, assignedTo);
        }

        var parser = NewExpressionParser(assignedTo: assignedTo);
        var value = parser.ParseCoalescedValue(member, location);
        _pos = parser.Position;
        NoteCutShort(value, location.TextSpan.Start);

        return value is null ? null : Computed(value);
    }

    private (
        AssignmentOperator Operator,
        bool Coalesces,
        LocationInfo Location
    )? ParseAssignmentOperator()
    {
        var location = LocationOf(Current);

        switch (Current.Kind)
        {
            case TokenKind.PlusEquals:
                _pos++;
                return (AssignmentOperator.Add, false, location);
            case TokenKind.MinusEquals:
                _pos++;
                return (AssignmentOperator.Subtract, false, location);
            case TokenKind.QuestionQuestionEquals:
                _pos++;
                return (AssignmentOperator.Replace, true, location);
            default:
                return Expect(
                    TokenKind.Equals,
                    "'=', '+=', '-=' or '??=' between the member and its value"
                )
                    ? (AssignmentOperator.Replace, false, location)
                    : null;
        }
    }

    // value := expression
    private CommandValue? ParseValue(ExpectedNull? assignedNull, AssignedMember assignedTo)
    {
        if (IsKeyword("null") && ValueEnd.IsAfter(_tokens, _pos))
        {
            var written = LocationOf(Current);
            _pos++;

            return new CommandValue(CommandValueKind.Null, "null", written);
        }

        return ValueOf(ParseExpression(assignedNull, assignedTo));
    }

    private CommandValue? ValueOf(Expression? expression) =>
        expression switch
        {
            null => null,
            ParameterExpression x => new CommandValue(
                CommandValueKind.Parameter,
                x.Name,
                x.Location
            ),
            LiteralExpression { Kind: LiteralKind.Text } x => new CommandValue(
                CommandValueKind.StringLiteral,
                x.Text,
                x.Location
            ),
            LiteralExpression { Kind: LiteralKind.Number } x => new CommandValue(
                CommandValueKind.NumberLiteral,
                x.Text,
                x.Location
            ),
            NameExpression { Segments.Count: 1 } x
                when _bindingNames.Contains(x.Segments[0].Text) => Referred(x.Segments[0]),
            var x => Computed(x),
        };

    // The value of a binding, by its name.
    private CommandValue Referred(NameSegment binding)
    {
        _said?.Use(binding.Text, binding.Location, _names);

        return new CommandValue(CommandValueKind.WithRef, binding.Text, binding.Location);
    }

    private static CommandValue Computed(Expression expression)
    {
        // A call alone is written without the parentheses around it.
        var value = expression.Unwrapped is FunctionExpression call ? call : expression;

        return new CommandValue(CommandValueKind.Computed, string.Empty, value.Location, value);
    }

    // Detects a removed 002 form appearing where a clause keyword was expected, emitting ORM020.
    private bool DetectRemovedClause()
    {
        if (FormerClauseReplacement() is { } replacement)
        {
            Removed($"'{Current.Text}' was replaced; write '{replacement}'");
            return true;
        }

        if (IsKeyword("filter"))
        {
            Removed(
                "'filter' was removed; use 'where' with C#/TypeScript operators (== != < <= > >= &&)"
            );
            return true;
        }

        if (Current.Kind == TokenKind.Dot)
        {
            Removed(
                "leading-dot members ('.field') were removed; use alias-qualified members like 'u.field'"
            );
            return true;
        }

        return false;
    }

    private string? FormerClauseReplacement() =>
        Current.Text switch
        {
            "limit" => "take",
            "offset" => "skip",
            _ => null,
        };

    private bool IsOrderBy() => IsKeyword("order") && Peek().Text == "by";

    private static string SharedByAlias(string subject, string other, string name) =>
        $"the alias of '{subject}' and the {other} '{name}' are two names of one scope; rename one of them";

    // The words of the language are read by where they are, so only those that start a value are no name.
    private string? ReservedName(string name) =>
        name is "true" or "false" or "null" ? "it is a value of the language"
        : name == "not" ? "it is read as an operator before a value"
        : ReservedNames.OfLanguage(name) is { } language ? language
        : _moduleNames.Functions.Contains(name) ? NamesInScope.TakenByFunction
        : null;

    // Whether a parameter could not be added to the unit under the name: of the names of the unit, those read so far are
    // known, also the 'with' of a block that ended.
    private bool IsTakenForParameter(string name) =>
        _parameterNames.Contains(name)
        || _declaredBindingNames.Contains(name)
        || _aliases.Exists(x => x.Text == name)
        || ReservedName(name) is not null;

    private bool ConsumeKeyword(string keyword)
    {
        if (!IsKeyword(keyword))
        {
            return false;
        }

        _pos++;
        return true;
    }

    private bool ExpectKeyword(string keyword, string? expected = null)
    {
        if (IsKeyword(keyword))
        {
            _pos++;
            return true;
        }

        ExpectAtCursor(keyword);
        ErrorWhereClauseMayStart(
            $"expected {expected ?? $"'{keyword}'"} but found '{Describe(Current)}'"
        );
        return false;
    }

    private void RecoverToUnitEnd()
    {
        // Skip to the matching brace depth of the next unit boundary (or EOF). Balances braces so a stray
        // '}' inside a body doesn't terminate recovery early.
        var depth = 0;
        while (Current.Kind != TokenKind.EndOfFile)
        {
            if (Current.Kind == TokenKind.LeftBrace)
            {
                depth++;
            }
            else if (Current.Kind == TokenKind.RightBrace)
            {
                _pos++;
                if (depth <= 1)
                {
                    return;
                }

                depth--;
                continue;
            }
            else if (depth == 0 && DeclarationWords.StartsUnit(Current, Peek()))
            {
                return;
            }

            _pos++;
        }
    }

    private bool Expect(TokenKind kind, string what)
    {
        if (Current.Kind == kind)
        {
            _pos++;
            return true;
        }

        Error($"expected {what} but found '{Describe(Current)}'");
        return false;
    }

    private void ClauseOrder(string clause, string canonical) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.WrongClauseOrder,
                LocationOf(Current),
                new EquatableArray<string>([clause, canonical])
            )
        );

    private void NotYetSupported(string message) =>
        _diagnostics.Add(Located(DiagnosticDescriptors.UnsupportedForm, Current, message));

    private void Removed(string message) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.RemovedSyntax,
                LocationOf(Current),
                new EquatableArray<string>([message])
            )
        );

    private void Error(string message) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.SyntaxError,
                LocationOf(Current),
                new EquatableArray<string>([message])
            )
        );

    private DiagnosticInfo Located(
        DiagnosticDescriptor descriptor,
        Token token,
        params string[] args
    ) => new(descriptor, LocationOf(token), new EquatableArray<string>(args));

    private LocationInfo LocationOf(Token token) => TokenLocation.Of(_filePath, token);

    private static NameExpression Member(
        string alias,
        LocationInfo aliasLocation,
        string column,
        LocationInfo columnLocation
    ) =>
        new(
            new EquatableArray<NameSegment>([
                new NameSegment(alias, aliasLocation),
                new NameSegment(column, columnLocation),
            ]),
            columnLocation
        );

    private static string Describe(Token token) =>
        token.Kind == TokenKind.EndOfFile ? "end of file" : token.Text;

    /// <summary>The clauses of a block as they are read.</summary>
    private sealed class BlockBody
    {
        public RowMemberUse Projects { get; init; }

        // Whether it is the query of an 'any' over no group.
        public bool IsTest { get; init; }

        // Whether it has a row is the same when its rows are distinct, and what a page has is not.
        public bool IgnoresDistinct => IsTest && !HasSkip && !HasTake;

        public List<QueryClause> Clauses { get; } = [];

        public SelectModel? Select { get; set; }

        public bool SelectsOneValue { get; set; }

        public LockClause? Lock { get; set; }

        public GroupClause? Group { get; set; }

        // Whether the page that is open has its 'skip' or its 'take'.
        public bool HasSkip { get; set; }

        public bool HasTake { get; set; }
    }

    // Where each part of the collection type of a parameter is written, which is one place for an alias of it all.
    private readonly record struct CollectionPlaces(
        LocationInfo Whole,
        LocationInfo Key,
        LocationInfo Element
    );

    private readonly record struct UpdateSelectionClauses(
        EquatableArray<OrderTerm> OrderBy,
        PageBound? Take,
        LocationInfo? SkipLocked
    );
}
