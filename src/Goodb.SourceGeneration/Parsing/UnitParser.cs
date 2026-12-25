using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Microsoft.CodeAnalysis.Text;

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
);

/// <summary>
/// Hand-written recursive-descent parser for the 003 LINQ-/SQL-hybrid GoodbQL unit grammar (one pass per
/// <c>.goql</c> file). A unit is <c>('query'|'mutation') snake_name '(' params ')' '{' body '}'</c>; statements
/// are newline-separated with an optional, tolerated <c>;</c>; <c>#</c> starts a line comment (handled by the
/// lexer). Members are alias-qualified (<c>alias.col</c>) and the alias is validated against the subject's
/// declared alias. Removed 002 forms (<c>command</c>, <c>= …</c>, leading-dot, <c>:=</c>, <c>and</c>/<c>or</c>)
/// produce a located migration diagnostic (ORM020) instead of a generic parse error. Produces the existing
/// <see cref="QueryModel"/> / <see cref="CommandModel"/> shapes so the 002 emitters need only small tweaks.
/// </summary>
internal sealed class UnitParser
{
    // Each level of a shape is a few frames of the stack, and a type and a join of the generated code.
    private const int MaxNesting = 32;

    private readonly string _filePath;
    private readonly List<Token> _tokens;
    private readonly List<DiagnosticInfo> _diagnostics = [];
    private readonly HashSet<string> _bindingNames = new(System.StringComparer.Ordinal);
    private int _pos;

    private UnitParser(string filePath, List<Token> tokens)
    {
        _filePath = filePath;
        _tokens = tokens;
    }

    public static UnitParseResult Parse(string filePath, string text)
    {
        var parser = new UnitParser(filePath, Lexer.Tokenize(text));
        return parser.ParseFile();
    }

    private Token Current => _tokens[_pos];

    private Token Peek() => _tokens[System.Math.Min(_pos + 1, _tokens.Count - 1)];

    private bool IsKeyword(string keyword) =>
        Current.Kind == TokenKind.Identifier && Current.Text == keyword;

    private UnitParseResult ParseFile()
    {
        ReportMalformedNumbers();

        var moduleName = "Goodb.Generated";
        var queries = new List<QueryModel>();
        var commands = new List<CommandModel>();

        if (IsKeyword("module"))
        {
            _pos++;

            // A declaration that follows `module` is not its name.
            if (
                Current.Kind == TokenKind.Identifier
                && (Peek().Kind == TokenKind.Semicolon || !IsDeclarationKeyword())
            )
            {
                moduleName = Current.Text;
                _pos++;
                SkipModuleSchema();
                Expect(TokenKind.Semicolon, "';' after the module declaration");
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
        else if (Current.Kind != TokenKind.EndOfFile)
        {
            // Said here for every file, whatever it declares: the schema side reads the same text.
            _diagnostics.Add(Located(DiagnosticDescriptors.MissingModule, Current));
        }

        while (Current.Kind != TokenKind.EndOfFile)
        {
            if (IsKeyword("group"))
            {
                ParseGroup(queries, commands);
            }
            else if (IsKeyword("entity") || IsKeyword("abstract") || IsKeyword("scalar"))
            {
                // Schema declarations (entities/scalars) share the unified .goql file; they are owned by the
                // SchemaParser. Skip their balanced { … } body silently so one file can hold both.
                RecoverToUnitEnd();
            }
            else
            {
                ParseUnit(queries, commands, inGroup: false);
            }
        }

        return new UnitParseResult(moduleName, queries, commands, _diagnostics);
    }

    // Said here for the whole file, whatever declares the number: the schema side reads the same text.
    private void ReportMalformedNumbers() =>
        _diagnostics.AddRange(
            _tokens
                .Where(x => x.Kind == TokenKind.MalformedNumber)
                .Select(x =>
                    Located(
                        DiagnosticDescriptors.SyntaxError,
                        x,
                        $"'{x.Text}' is not a number; write the digits 0 to 9, with at least one after a point, such as 5 or 5.0"
                    )
                )
        );

    // The database schema of the module is read, and checked, by the SchemaParser.
    private void SkipModuleSchema()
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

    // group := 'group' snake_name '{' (query | mutation)* '}'   — one level (022).
    private void ParseGroup(List<QueryModel> queries, List<CommandModel> commands)
    {
        _pos++; // 'group'

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a group name after 'group'");
            RecoverToUnitEnd();
            return;
        }

        var authored = Current.Text;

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
                ParseUnit(groupQueries, groupCommands, inGroup: true);
            }
        }

        Expect(TokenKind.RightBrace, "'}' to close the group");
        queries.AddRange(groupQueries.Select(x => x with { Group = group }));
        commands.AddRange(groupCommands.Select(x => x with { Group = group }));
    }

    // Parses one unit. One that has an error is skipped whole, wherever its parser stopped, and the syntax errors
    // that follow from its first one are dropped.
    private void ParseUnit(List<QueryModel> queries, List<CommandModel> commands, bool inGroup)
    {
        var start = _pos;
        var reported = _diagnostics.Count;

        ParseDeclaredUnit(queries, commands, inGroup);

        if (_diagnostics.Count > reported)
        {
            DropSyntaxErrorsAfter(reported);
            _pos = EndOfUnit(start, inGroup);
        }
    }

    private bool IsDeclarationKeyword() =>
        IsKeyword("entity")
        || IsKeyword("abstract")
        || IsKeyword("scalar")
        || IsKeyword("query")
        || IsKeyword("mutation")
        || IsKeyword("group");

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
        var i = start + 1;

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

    // Outside braces a declaration keyword is enough, unless it names a parameter or a unit. Inside them, only the whole header
    // of a unit is one: the unit before it lacks its '}'.
    private bool StartsDeclaration(int index, int depth)
    {
        var token = _tokens[index];

        if (
            token.Kind != TokenKind.Identifier
            || token.Text
                is not (
                    "query"
                    or "mutation"
                    or "command"
                    or "group"
                    or "entity"
                    or "abstract"
                    or "scalar"
                )
        )
        {
            return false;
        }

        if (depth == 0)
        {
            return _tokens[index + 1].Kind is not (TokenKind.Colon or TokenKind.LeftParen);
        }

        return token.Text is "query" or "mutation"
            && _tokens[index + 1].Kind == TokenKind.Identifier
            && _tokens[index + 2].Kind == TokenKind.LeftParen;
    }

    private void ParseDeclaredUnit(
        List<QueryModel> queries,
        List<CommandModel> commands,
        bool inGroup
    )
    {
        if (IsKeyword("query"))
        {
            var query = ParseQuery();

            if (query is not null)
            {
                queries.Add(query);
            }
        }
        else if (IsKeyword("mutation"))
        {
            var command = ParseMutation();

            if (command is not null)
            {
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
                ? "'query' or 'mutation'"
                : "'entity', 'abstract entity', 'scalar', 'query', 'mutation' or 'group'";

            Error($"unexpected '{Describe(Current)}'; expected {expected}");
        }
    }

    // query := 'query' snake_name '(' params? ')' '{' from where? (order by)* select '}'
    private QueryModel? ParseQuery()
    {
        _pos++; // 'query'
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a query name after 'query'");
            return null;
        }

        var name = Current.Text;
        var nameLocation = LocationOf(Current);
        _pos++;

        if (!Expect(TokenKind.LeftParen, "'(' to open the parameter list"))
        {
            return null;
        }

        var parameters = ParseParameters();

        // Removed 002 form: `query Name(...) = select …;`.
        if (Current.Kind == TokenKind.Equals)
        {
            Removed(
                "the '= select …;' form was removed; write 'query name(...) { from Entity alias … select … }' instead"
            );
            return null;
        }

        if (!Expect(TokenKind.LeftBrace, "'{' to open the query body"))
        {
            return null;
        }

        // 'from' Entity alias
        if (!ExpectKeyword("from"))
        {
            return null;
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected an entity name after 'from'");
            return null;
        }

        var entity = Current.Text;
        _pos++;

        var alias = ParseAlias(entity);
        if (alias is null)
        {
            return null;
        }

        var filters = new List<FilterCondition>();
        var orderBy = new List<OrderTerm>();
        var projection = new List<SelectedMember>();
        SelectShape? shape = null;
        FreeComposition? composition = null;
        string? intoType = null;
        var seenWhere = false;
        var seenOrder = false;
        var seenSelect = false;

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            if (IsKeyword("where"))
            {
                if (seenOrder || seenSelect)
                {
                    ClauseOrder("where", "from → where → order by → select");
                }

                seenWhere = true;
                _pos++;
                ParseWherePredicate(alias, filters);
            }
            else if (IsKeyword("order"))
            {
                if (seenSelect)
                {
                    ClauseOrder("order by", "from → where → order by → select");
                }

                seenOrder = true;
                _pos++;
                ParseOrderBy(alias, orderBy);
            }
            else if (IsKeyword("select"))
            {
                seenSelect = true;
                _pos++;
                if (!ParseSelect(alias, projection, out shape, out composition))
                {
                    return null;
                }

                // 009 US3: optional `into <Type>` binds the result to a user-owned record type.
                if (IsKeyword("into"))
                {
                    _pos++;
                    intoType = ParseTypeName();
                    if (intoType is null)
                    {
                        return null;
                    }
                }
            }
            else if (Current.Kind == TokenKind.Semicolon)
            {
                _pos++; // tolerated statement separator
            }
            else if (DetectRemovedClause())
            {
                return null;
            }
            else
            {
                Error(
                    $"unexpected '{Describe(Current)}' in the query body; expected 'where', 'order by', or 'select'"
                );
                return null;
            }
        }

        Expect(TokenKind.RightBrace, "'}' to close the query");

        if (!seenSelect)
        {
            Error($"query '{name}' is missing a 'select' clause");
        }

        _ = seenWhere; // tracked for clause-order validation only

        return new QueryModel(
            name,
            entity,
            alias,
            new EquatableArray<QueryParameter>([.. parameters]),
            new EquatableArray<SelectedMember>([.. projection]),
            new EquatableArray<FilterCondition>([.. filters]),
            new EquatableArray<OrderTerm>([.. orderBy]),
            Limit: null,
            Offset: null,
            Shape: shape,
            Composition: composition,
            IntoType: intoType,
            NameLocation: nameLocation
        );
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
        _pos++;
        while (Current.Kind == TokenKind.Dot)
        {
            _pos++;
            if (Current.Kind != TokenKind.Identifier)
            {
                Error("expected an identifier after '.' in the type name");
                return null;
            }

            sb.Append('.').Append(Current.Text);
            _pos++;
        }

        return sb.ToString();
    }

    // mutation := 'mutation' snake_name '(' params? ')' '{' command '}'
    // command  := insert Entity alias '{' assignment* '}' | update Entity alias where set '{' … '}' | delete Entity alias where
    private CommandModel? ParseMutation()
    {
        _pos++; // 'mutation'
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a mutation name after 'mutation'");
            return null;
        }

        var name = Current.Text;
        var nameLocation = LocationOf(Current);
        _pos++;

        if (!Expect(TokenKind.LeftParen, "'(' to open the parameter list"))
        {
            return null;
        }

        var parameters = ParseParameters();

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

        // 003 (FR-021/FR-022): zero or more `with name = ( command )` bindings, then the terminal command.
        // Each binding runs as its own statement; its result is referable downstream by name (WithRef value).
        _bindingNames.Clear();
        var bindings = new List<WithBinding>();
        while (IsKeyword("with"))
        {
            _pos++; // 'with'
            if (Current.Kind != TokenKind.Identifier || IsReserved(Current.Text))
            {
                Error($"expected a binding name after 'with' but found '{Describe(Current)}'");
                return null;
            }

            var bindingName = Current.Text;
            RefuseReservedName(Current);

            RefuseRepeatedName(
                Current,
                isParameter: parameters.Any(x => x.Name == bindingName),
                isBinding: _bindingNames.Contains(bindingName)
            );

            _pos++;
            if (
                !Expect(TokenKind.Equals, "'=' after the with-binding name")
                || !Expect(TokenKind.LeftParen, "'(' to open the bound command")
            )
            {
                return null;
            }

            var bound = ParseCommandCore(bindingName, parameters);
            if (bound is null || !Expect(TokenKind.RightParen, "')' to close the bound command"))
            {
                return null;
            }

            bindings.Add(new WithBinding(bindingName, bound));
            _bindingNames.Add(bindingName);
        }

        var terminal = ParseCommandCore(name, parameters);
        if (terminal is null)
        {
            return null;
        }

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            if (Current.Kind == TokenKind.Semicolon)
            {
                _pos++;
                continue;
            }

            Error($"unexpected '{Describe(Current)}' after the mutation's terminal command");
            return null;
        }

        Expect(TokenKind.RightBrace, "'}' to close the mutation");

        return terminal with
        {
            Bindings = new EquatableArray<WithBinding>([.. bindings]),
            NameLocation = nameLocation,
        };
    }

    // Parses one command core — `insert|update|delete Entity alias <body> [returning]` — without the
    // enclosing mutation braces or binding parens. Shared by `with` bindings and the terminal command.
    // Returns null on error WITHOUT recovering (the caller — ParseMutation — recovers the unit once).
    private CommandModel? ParseCommandCore(string name, List<QueryParameter> parameters)
    {
        CommandKind kind;
        if (IsKeyword("insert"))
        {
            kind = CommandKind.Insert;
        }
        else if (IsKeyword("update"))
        {
            kind = CommandKind.Update;
        }
        else if (IsKeyword("delete"))
        {
            kind = CommandKind.Delete;
        }
        else
        {
            Error($"expected 'insert', 'update', or 'delete' but found '{Describe(Current)}'");
            return null;
        }

        _pos++; // kind keyword
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected an entity name");
            return null;
        }

        var entity = Current.Text;
        _pos++;

        var alias = ParseAlias(entity);
        if (alias is null)
        {
            return null;
        }

        var assignments = new List<Assignment>();
        var filters = new List<FilterCondition>();

        if (kind == CommandKind.Insert)
        {
            ParseAssignmentBlock(alias, assignments);
        }
        else
        {
            // update/delete: 'where' predicate is required, then 'set { … }' for update.
            if (!ExpectKeyword("where"))
            {
                return null;
            }

            ParseWherePredicate(alias, filters);

            if (kind == CommandKind.Update)
            {
                if (!ExpectKeyword("set"))
                {
                    return null;
                }

                ParseAssignmentBlock(alias, assignments);
            }
        }

        // Optional `returning` clause shapes the result (FR-017).
        ReturningShape? returning = null;
        if (IsKeyword("returning"))
        {
            _pos++;
            returning = ParseReturning(alias);
            if (returning is null)
            {
                return null;
            }
        }

        return new CommandModel(
            name,
            kind,
            entity,
            alias,
            new EquatableArray<QueryParameter>([.. parameters]),
            new EquatableArray<Assignment>([.. assignments]),
            new EquatableArray<FilterCondition>([.. filters]),
            returning
        );
    }

    // alias := IDENT (required; missing → ORM021). A reserved clause/keyword token cannot be an alias (so
    // `from Widget where …` reports a missing alias rather than swallowing `where`). The entity name is
    // reused only for the message.
    private string? ParseAlias(string entity)
    {
        if (Current.Kind != TokenKind.Identifier || IsReserved(Current.Text))
        {
            _diagnostics.Add(Located(DiagnosticDescriptors.MissingAlias, Current, entity));
            return null;
        }

        var alias = Current.Text;
        _pos++;
        return alias;
    }

    // Clause/structural keywords that may immediately follow a subject; they can never be an alias.
    private static bool IsReserved(string text) =>
        text
            is "where"
                or "order"
                or "select"
                or "set"
                or "from"
                or "insert"
                or "update"
                or "delete"
                or "query"
                or "mutation"
                or "returning"
                or "with"
                or "and"
                or "or";

    // The generated method declares its own names with this prefix, in the scope of these.
    private void RefuseReservedName(Token name)
    {
        if (name.Text.StartsWith(MethodScope.ReservedPrefix, System.StringComparison.Ordinal))
        {
            _diagnostics.Add(Located(DiagnosticDescriptors.ReservedPrefixName, name, name.Text));
        }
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

    private List<QueryParameter> ParseParameters()
    {
        var parameters = new List<QueryParameter>();
        while (Current.Kind != TokenKind.RightParen && Current.Kind != TokenKind.EndOfFile)
        {
            if (Current.Kind != TokenKind.Identifier)
            {
                Error("expected a parameter name");
                break;
            }

            var paramName = Current.Text;
            RefuseReservedName(Current);

            RefuseRepeatedName(
                Current,
                isParameter: parameters.Any(x => x.Name == paramName),
                isBinding: false
            );

            _pos++;
            Expect(TokenKind.Colon, "':' between the parameter name and its type");

            // Optional parameter (FR-012/FR-031): `name: optional Type`.
            var isOptional = false;
            if (IsKeyword("optional"))
            {
                isOptional = true;
                _pos++;
            }

            if (Current.Kind != TokenKind.Identifier)
            {
                Error("expected a parameter type");
                break;
            }

            var dslType = Current.Text;
            _pos++;
            var clrType = TypeMap.TryMap(dslType, out var mapped) ? mapped : string.Empty;
            if (clrType.Length == 0)
            {
                Error($"unknown parameter type '{dslType}'");
            }

            parameters.Add(new QueryParameter(paramName, dslType, clrType, isOptional));

            if (Current.Kind == TokenKind.Comma)
            {
                _pos++;
            }
        }

        Expect(TokenKind.RightParen, "')' to close the parameter list");
        return parameters;
    }

    // where := predicate ('&&' predicate)* ; predicate := member cmp-op value
    // 003 IN scope: conjunction (`&&`) only → flattened into the ANDed filter list.
    private void ParseWherePredicate(string alias, List<FilterCondition> filters)
    {
        while (true)
        {
            var condition = ParseComparison(alias);
            if (condition is not null)
            {
                filters.Add(condition);
            }

            if (Current.Kind == TokenKind.AmpAmp)
            {
                _pos++;
                continue;
            }

            // Removed 002 form: keyword connectives `and`/`or`.
            if (IsKeyword("and") || IsKeyword("or"))
            {
                Removed(
                    $"keyword connective '{Current.Text}' was removed; use '&&' (and) or '||' (or)"
                );
                break;
            }

            // TODO(003): `||` and `!` logical operators are deferred.
            if (Current.Kind == TokenKind.PipePipe || Current.Kind == TokenKind.Bang)
            {
                Error(
                    $"the '{Current.Text}' logical operator is not supported yet (only '&&' conjunction)"
                );
                break;
            }

            break;
        }
    }

    private FilterCondition? ParseComparison(string alias)
    {
        // 009 P-B: a comparison's left side may navigate to-one references (alias.ref.[ref.]*column).
        var path = ParseMemberPath(alias);
        if (path is null || path.Count == 0)
        {
            return null;
        }

        var column = path[path.Count - 1];
        var navRefs = path.GetRange(0, path.Count - 1);

        var op = ParseOperator();
        if (op is null)
        {
            return null;
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a parameter on the right side of the comparison");
            return null;
        }

        var paramName = Current.Text;
        _pos++;
        return new FilterCondition(
            column,
            op.Value,
            paramName,
            new EquatableArray<string>([.. navRefs])
        );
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
            _diagnostics.Add(Located(DiagnosticDescriptors.UnqualifiedMember, Current, first));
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
            _diagnostics.Add(Located(DiagnosticDescriptors.UndeclaredAlias, aliasToken, first));
            return null;
        }

        if (segments.Count > MaxNesting)
        {
            Error($"a member path has at most {MaxNesting} members after the alias");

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

        // Unqualified member: `email` without `.column` after it.
        if (Peek().Kind != TokenKind.Dot)
        {
            _diagnostics.Add(Located(DiagnosticDescriptors.UnqualifiedMember, Current, first));
            _pos++;
            return null;
        }

        _pos++; // alias
        _pos++; // '.'

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a member name after '.'");
            return null;
        }

        var member = Current.Text;
        _pos++;

        if (first != subjectAlias)
        {
            _diagnostics.Add(Located(DiagnosticDescriptors.UndeclaredAlias, Current, first));
            return null;
        }

        return member;
    }

    private CompareOp? ParseOperator()
    {
        switch (Current.Kind)
        {
            case TokenKind.EqualEqual:
                _pos++;
                return CompareOp.Eq;
            case TokenKind.BangEqual:
                _pos++;
                return CompareOp.Neq;
            case TokenKind.LeftAngle:
                _pos++;
                return CompareOp.Lt;
            case TokenKind.RightAngle:
                _pos++;
                return CompareOp.Gt;
            case TokenKind.LessEqual:
                _pos++;
                return CompareOp.Le;
            case TokenKind.GreaterEqual:
                _pos++;
                return CompareOp.Ge;
            case TokenKind.Equals:
                // Removed 002 form: single '=' as comparison.
                Removed("single '=' is assignment; use '==' for equality comparison");
                return null;
            default:
                Error($"expected a comparison operator but found '{Describe(Current)}'");
                return null;
        }
    }

    // order by := 'order' 'by' term (',' term)* ; term := member ('asc'|'desc')?
    private void ParseOrderBy(string alias, List<OrderTerm> terms)
    {
        if (!ExpectKeyword("by"))
        {
            return;
        }

        while (true)
        {
            var column = ParseMemberRef(alias);
            if (column is null)
            {
                break;
            }

            var descending = false;
            if (IsKeyword("asc"))
            {
                _pos++;
            }
            else if (IsKeyword("desc"))
            {
                descending = true;
                _pos++;
            }

            terms.Add(new OrderTerm(column, descending));

            if (Current.Kind == TokenKind.Comma)
            {
                _pos++;
                continue;
            }

            break;
        }
    }

    // select := alias  |  alias '{' shape-node* '}'  |  '{' member (','? member)* '}'
    // (the middle form is the 009 root-object shape; commas optional; newline-separated)
    private bool ParseSelect(
        string alias,
        List<SelectedMember> projection,
        out SelectShape? shape,
        out FreeComposition? composition
    )
    {
        shape = null;
        composition = null;

        // 009 US1: root-object shape — `select alias { … }` (alias immediately before a brace).
        if (Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.LeftBrace)
        {
            var selectedAlias = Current.Text;
            _pos++; // alias
            if (selectedAlias != alias)
            {
                _diagnostics.Add(
                    Located(DiagnosticDescriptors.UndeclaredAlias, _tokens[_pos - 1], selectedAlias)
                );
                return false;
            }

            var nodes = ParseShapeBlock(depth: 1);
            if (nodes is null)
            {
                return false;
            }

            shape = new SelectShape(alias, new EquatableArray<ShapeNode>([.. nodes]));
            return true;
        }

        if (Current.Kind == TokenKind.LeftBrace)
        {
            // 009 US2: free composition — `{ name = path, … }` (named members; an '=' after the first
            // member name distinguishes it from a flat `{ alias.field … }` projection).
            if (
                _pos + 2 < _tokens.Count
                && _tokens[_pos + 1].Kind == TokenKind.Identifier
                && _tokens[_pos + 2].Kind == TokenKind.Equals
            )
            {
                _pos++; // '{'
                var members = new List<CompositionMember>();
                while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
                {
                    if (Current.Kind != TokenKind.Identifier)
                    {
                        Error(
                            $"expected a composition member name but found '{Describe(Current)}'"
                        );
                        return false;
                    }

                    var name = Current.Text;
                    var location = LocationOf(Current);
                    _pos++;
                    if (!Expect(TokenKind.Equals, "'=' after the composition member name"))
                    {
                        return false;
                    }

                    var path = ParseMemberPath(alias);
                    if (path is null || path.Count == 0)
                    {
                        return false;
                    }

                    members.Add(
                        new CompositionMember(
                            name,
                            alias,
                            new EquatableArray<string>([.. path]),
                            location
                        )
                    );

                    if (Current.Kind == TokenKind.Comma)
                    {
                        _pos++;
                    }
                }

                if (!Expect(TokenKind.RightBrace, "'}' to close the composition"))
                {
                    return false;
                }

                composition = new FreeComposition(
                    new EquatableArray<CompositionMember>([.. members])
                );
                return true;
            }

            _pos++; // '{'
            while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
            {
                var member = ParseSelectedMember(alias);
                if (member is null)
                {
                    return false;
                }

                projection.Add(member);

                if (Current.Kind == TokenKind.Comma)
                {
                    _pos++;
                }
            }

            return Expect(TokenKind.RightBrace, "'}' to close the projection");
        }

        // `select alias` → full entity.
        if (Current.Kind == TokenKind.Identifier)
        {
            var selected = Current.Text;
            _pos++;
            if (selected != alias)
            {
                _diagnostics.Add(
                    Located(DiagnosticDescriptors.UndeclaredAlias, _tokens[_pos - 1], selected)
                );
                return false;
            }

            return true;
        }

        Error(
            $"expected an alias or a '{{ … }}' projection after 'select' but found '{Describe(Current)}'"
        );
        return false;
    }

    // shape-block := '{' shape-node (','? shape-node)* '}' ; shape-node := IDENT | IDENT ':' shape-block
    // (009 US1; bare field/reference names — resolved against the node's entity by the validator/emitter).
    private List<ShapeNode>? ParseShapeBlock(int depth)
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
        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            if (Current.Kind != TokenKind.Identifier)
            {
                Error(
                    $"expected a field or reference name in the shape but found '{Describe(Current)}'"
                );
                return null;
            }

            var name = Current.Text;
            var location = LocationOf(Current);
            _pos++;

            if (Current.Kind == TokenKind.Colon)
            {
                _pos++; // ':'
                var children = ParseShapeBlock(depth + 1);
                if (children is null)
                {
                    return null;
                }

                var nested = new EquatableArray<ShapeNode>([.. children]);
                nodes.Add(new ShapeNode(name, true, nested, location));
            }
            else
            {
                nodes.Add(new ShapeNode(name, false, new EquatableArray<ShapeNode>([]), location));
            }

            if (Current.Kind == TokenKind.Comma)
            {
                _pos++;
            }
        }

        if (nodes.Count == 0)
        {
            Error("a shape needs at least one member between '{' and '}'");
            return null;
        }

        return Expect(TokenKind.RightBrace, "'}' to close the shape") ? nodes : null;
    }

    // returning := alias | '{' member (','? member)* '}' | alias '.' member  (mirrors select + a scalar form)
    private ReturningShape? ParseReturning(string alias)
    {
        if (Current.Kind == TokenKind.LeftBrace)
        {
            _pos++; // '{'
            var members = new List<SelectedMember>();
            while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
            {
                var member = ParseSelectedMember(alias);
                if (member is null)
                {
                    return null;
                }

                members.Add(member);
                if (Current.Kind == TokenKind.Comma)
                {
                    _pos++;
                }
            }

            return Expect(TokenKind.RightBrace, "'}' to close the returning projection")
                ? new ReturningShape(
                    ReturningKind.Projection,
                    new EquatableArray<SelectedMember>([.. members])
                )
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
            var member = ParseSelectedMember(alias);
            return member is null
                ? null
                : new ReturningShape(
                    ReturningKind.Scalar,
                    new EquatableArray<SelectedMember>([member])
                );
        }

        var selected = Current.Text;
        _pos++;
        if (selected != alias)
        {
            _diagnostics.Add(
                Located(DiagnosticDescriptors.UndeclaredAlias, _tokens[_pos - 1], selected)
            );
            return null;
        }

        return new ReturningShape(ReturningKind.Entity, new EquatableArray<SelectedMember>([]));
    }

    // The member named by `alias.member`, placed where the member itself is written.
    private SelectedMember? ParseSelectedMember(string alias)
    {
        var location = LocationOf(_tokens[System.Math.Min(_pos + 2, _tokens.Count - 1)]);

        return ParseMemberRef(alias) is { } name ? new SelectedMember(name, location) : null;
    }

    // '{' (member '=' value)* '}' — assignments are alias-qualified; '=' is assignment.
    private void ParseAssignmentBlock(string alias, List<Assignment> assignments)
    {
        if (!Expect(TokenKind.LeftBrace, "'{' to open the assignment block"))
        {
            return;
        }

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            // Removed 002 form: `column := value` (no alias, ':=' assignment).
            if (Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.Assign)
            {
                Removed("':=' assignment was removed; write 'alias.column = value'");
                return;
            }

            var column = ParseMemberRef(alias);
            if (column is null)
            {
                return;
            }

            if (Current.Kind == TokenKind.Assign)
            {
                Removed("':=' assignment was removed; write 'alias.column = value'");
                return;
            }

            if (!Expect(TokenKind.Equals, "'=' between the member and its value"))
            {
                return;
            }

            var value = ParseValue();
            if (value is not null)
            {
                assignments.Add(new Assignment(column, value));
            }

            if (Current.Kind == TokenKind.Comma)
            {
                _pos++;
            }
        }

        Expect(TokenKind.RightBrace, "'}' to close the assignment block");
    }

    // value := STRING | '-'? NUMBER | IDENT '::' IDENT '(' ')' | IDENT(param)
    private CommandValue? ParseValue()
    {
        switch (Current.Kind)
        {
            case TokenKind.String:
                var s = Current.Text;
                _pos++;
                return new CommandValue(CommandValueKind.StringLiteral, s);
            case TokenKind.Number or TokenKind.MalformedNumber:
                var n = Current.Text;
                _pos++;
                return new CommandValue(CommandValueKind.NumberLiteral, n);
            // The lexer keeps a minus apart from its number.
            case TokenKind.Unknown when Current.Text == "-" && Peek().IsNumber:
                _pos++; // '-'
                var negative = "-" + Current.Text;
                _pos++;
                return new CommandValue(CommandValueKind.NumberLiteral, negative);
            case TokenKind.Identifier when Peek().Kind == TokenKind.DoubleColon:
                _pos++; // namespace
                _pos++; // '::'
                if (Current.Kind != TokenKind.Identifier)
                {
                    Error("expected a native function name after '::'");
                    return null;
                }

                var func = Current.Text;
                _pos++;
                Expect(TokenKind.LeftParen, "'(' after the native function name");
                Expect(TokenKind.RightParen, "')' to close the native function call");
                return new CommandValue(CommandValueKind.NativeCall, func);
            case TokenKind.Identifier:
                var param = Current.Text;
                _pos++;
                // A bare identifier naming a `with` binding is a WithRef (FR-021); otherwise a parameter.
                return new CommandValue(
                    _bindingNames.Contains(param)
                        ? CommandValueKind.WithRef
                        : CommandValueKind.Parameter,
                    param
                );
            default:
                Error(
                    $"expected a value (parameter, literal, or native call) but found '{Describe(Current)}'"
                );
                return null;
        }
    }

    // Detects a removed 002 form appearing where a clause keyword was expected, emitting ORM020.
    private bool DetectRemovedClause()
    {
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

    private bool ExpectKeyword(string keyword)
    {
        if (IsKeyword(keyword))
        {
            _pos++;
            return true;
        }

        Error($"expected '{keyword}' but found '{Describe(Current)}'");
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
            else if (
                depth == 0
                && (
                    IsKeyword("query")
                    || IsKeyword("mutation")
                    || IsKeyword("command")
                    || IsKeyword("group")
                )
            )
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
        Microsoft.CodeAnalysis.DiagnosticDescriptor descriptor,
        Token token,
        params string[] args
    ) => new(descriptor, LocationOf(token), new EquatableArray<string>(args));

    private LocationInfo LocationOf(Token token) =>
        new(
            _filePath,
            new TextSpan(token.Start, token.Length == 0 ? 1 : token.Length),
            new LinePositionSpan(
                new LinePosition(token.Line, token.Column),
                new LinePosition(token.Line, token.Column + (token.Length == 0 ? 1 : token.Length))
            )
        );

    private static string Describe(Token token) =>
        token.Kind == TokenKind.EndOfFile ? "end of file" : token.Text;
}
