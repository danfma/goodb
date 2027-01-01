using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>
/// Reads one migration (031) into its syntax tree. Members, types, annotations, values and expressions are read as those
/// of a schema are. After a mistake it goes on with the next statement or change.
/// </summary>
internal sealed partial class MigrationParser
{
    private static readonly string[] ChangeWords =
    [
        "add",
        "adopt",
        "alter",
        "restore",
        "rename",
        "keep",
        "drop",
        "remove",
    ];

    private readonly string _text;
    private readonly List<DiagnosticInfo> _diagnostics = [];
    private readonly TokenStream _tokens;
    private readonly MemberParser _members;
    private readonly CollectionMemberReader _collections;
    private readonly ValueCollectionDeclaration _values;
    private readonly TableCollectionDeclaration _tables;
    private bool _isWithoutTransaction;
    private int _blockDepth;

    // Reads the data statements over a copy of the tokens, made once when the first one is met.
    private UnitParser? _units;

    private MigrationParser(string path, string text, bool isAdded)
    {
        _text = text;

        _tokens = new TokenStream(
            path,
            text,
            _diagnostics,
            boundary: MigrationStatementBoundary.Instance
        )
        {
            TakesIndexExpressions = true,
        };

        // A migration declares no scalar and has no alias.
        var scalars = new Dictionary<string, ScalarTypeModel>();
        _members = new MemberParser(_tokens, scalars, ModuleNames.None, refusesOneLength: isAdded);

        _collections = new CollectionMemberReader(
            _tokens,
            ModuleNames.None,
            scalars,
            new BrokenTypeUses()
        );

        _values = new ValueCollectionDeclaration(_tokens, scalars, FileImports.None);
        _tables = new TableCollectionDeclaration(_tokens, scalars, FileImports.None);
    }

    /// <param name="path">The file.</param>
    /// <param name="text">Its text.</param>
    /// <param name="isAdded">
    /// Whether the lock has no line for it yet: what a recorded file may still say and a new one may not (079).
    /// </param>
    public static MigrationFile Parse(string path, string text, bool isAdded = false)
    {
        // A byte order mark is no part of the text. It is taken off here alone: who reads a file keeps it, and so
        // whoever writes the file again gives it back.
        var unmarked = text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
        var parser = new MigrationParser(path, unmarked, isAdded);
        var statements = parser.ReadStatements();
        parser._tokens.ReportMalformedTokens();

        var diagnostics = RemovedFormSuggestion.Held(
            parser._diagnostics,
            parser._tokens.Suggestions,
            namesCollide: false
        );

        return new MigrationFile(
            path,
            parser._isWithoutTransaction,
            new EquatableArray<ChangeStatement>([.. statements]),
            new EquatableArray<DiagnosticInfo>([.. diagnostics.Select(AsOfAMigration)])
        );
    }

    private List<ChangeStatement> ReadStatements()
    {
        var statements = new List<ChangeStatement>();
        ReadWithoutTransaction();

        while (!_tokens.IsAtEnd)
        {
            if (ReadStatement() is not { } statement)
            {
                SkipStrayBrace();

                continue;
            }

            if (_isWithoutTransaction && statement is not SqlBlock)
            {
                _tokens.Report(
                    DiagnosticDescriptors.InvalidWithoutTransaction,
                    statement.Location,
                    "a migration without a transaction holds 'sql' blocks only."
                );
            }

            statements.Add(statement);
        }

        return statements;
    }

    // The '}' left where what could not be read was skipped: it closes nothing, and says nothing more.
    private void SkipStrayBrace()
    {
        if (_tokens.Accept(TokenKind.RightBrace))
        {
            _tokens.Accept(TokenKind.Semicolon);
        }
    }

    private void ReadWithoutTransaction()
    {
        if (!_tokens.IsKeyword("without"))
        {
            return;
        }

        _tokens.Advance();

        if (!_tokens.IsKeyword("transaction"))
        {
            Expected("'transaction' after 'without'");
            SkipRestOfBlock();

            return;
        }

        _tokens.Advance();
        _isWithoutTransaction = true;
        ExpectEnd();
    }

    // Consumes one token at least. Null once what could not be read is reported and skipped.
    private ChangeStatement? ReadStatement()
    {
        RefuseDangling(AnnotationReader.ReadInFront(_tokens));

        return _tokens.Current.Kind switch
        {
            TokenKind.EndOfFile => null,
            TokenKind.Identifier when StartsDatabaseStatement() => ReadDatabaseSql(),
            TokenKind.Identifier => ReadUnannotated(),
            _ => RefuseStatement(),
        };
    }

    private ChangeStatement? ReadUnannotated() =>
        _tokens.Current.Text switch
        {
            "create" => ReadCreate(),
            "external" => ReadWhole(EntityOrigin.External),
            "adopt" => ReadWhole(EntityOrigin.Adopted),
            "alter" => ReadAlter(),
            "module" => ReadModuleScope(),
            "rename" => ReadRename(),
            "keep" or "restore" or "drop" => ReadDisposal(),
            "declare" => ReadDeclare(),
            SqlBlockHeader.Keyword => ReadSql(),
            "todo" => ReadTodo(),
            "insert" or "update" or "delete" => ReadData(),
            _ => RefuseStatement(),
        };

    private ChangeStatement? RefuseStatement()
    {
        if (NamesACall())
        {
            _tokens.Error(ReasonsOfNoCall.InAMigration);
            SkipUnexpectedStatement();

            return null;
        }

        Expected(
            "'module', 'create', 'external', 'adopt', 'alter', 'rename', 'keep', 'restore', 'drop', 'declare', "
                + "'sql', 'insert', 'update', 'delete' or 'todo'"
        );

        SkipUnexpectedStatement();

        return null;
    }

    // 'name(' or 'module.name(', which a mutation has as a command (110).
    private bool NamesACall() =>
        _tokens.Current.Kind == TokenKind.Identifier
        && (
            _tokens.Peek.Kind == TokenKind.LeftParen
            || (
                _tokens.Peek.Kind == TokenKind.Dot
                && _tokens.PeekAt(2).Kind == TokenKind.Identifier
                && _tokens.PeekAt(3).Kind == TokenKind.LeftParen
            )
        );

    private ModuleScope? ReadModuleScope()
    {
        var keyword = _tokens.Advance();

        if (ReadModuleName() is not { } module)
        {
            return null;
        }

        ExpectEnd();

        return new ModuleScope(module, _tokens.LocationOf(keyword));
    }

    private Todo ReadTodo()
    {
        var keyword = _tokens.Advance();
        ExpectEnd();

        return new Todo(_tokens.LocationOf(keyword));
    }

    // "create" ( "module" Name annotations | annotations "entity" … )
    private StructuralStatement? ReadCreate()
    {
        var keyword = _tokens.Advance();
        var location = _tokens.LocationOf(keyword);
        var annotations = AnnotationReader.ReadInFront(_tokens);

        if (ExtensionWord.StartsAt(_tokens))
        {
            RefuseDangling(annotations);

            return ReadExtensionSchema(keyword.Text, location);
        }

        if (_tokens.IsKeyword("module"))
        {
            _tokens.Advance();

            if (ReadModuleName() is not { } module)
            {
                return null;
            }

            var after = AnnotationReader.ReadOnSameLine(_tokens);
            var declared = new LineAnnotations(annotations, after);
            var schema = ReadModuleSchema(declared.All, module);
            ExpectEnd();
            declared.ReportOldPlace(_tokens, "'module'", x => $"create module {module.Name}{x}");

            return new CreateModule(module, schema, location);
        }

        if (_tokens.IsKeyword("entity"))
        {
            _tokens.Advance();

            return ReadCreatedEntity(annotations, location, keyword.Text);
        }

        if (_tokens.IsKeyword("view"))
        {
            return ReadView(annotations, location, isNew: true);
        }

        if (_tokens.IsKeyword("function"))
        {
            return ReadFunction(annotations) is { } function
                ? new CreateFunction(function, location)
                : null;
        }

        RefuseDangling(annotations);

        if (_tokens.IsKeyword("session"))
        {
            return ReadSession() is { } session ? new CreateSession(session, location) : null;
        }

        Expected("'module', 'entity', 'view', 'session' or 'function' after 'create'");
        SkipRestOfBlock();

        return null;
    }

    // ( "external" | "adopt" ) annotations "entity" … , with the body of 'create entity', as "external" annotations "view"
    // has too; "adopt" annotations "view" has the query of 'create view'.
    private StructuralStatement? ReadWhole(EntityOrigin origin)
    {
        var keyword = _tokens.Advance();
        var location = _tokens.LocationOf(keyword);
        var annotations = AnnotationReader.ReadInFront(_tokens);

        if (_tokens.IsKeyword("entity"))
        {
            _tokens.Advance();

            return ReadCreatedEntity(annotations, location, keyword.Text) is { } statement
                ? statement with
                {
                    Origin = origin,
                }
                : null;
        }

        if (_tokens.IsKeyword("view"))
        {
            return origin == EntityOrigin.External
                ? ReadExternalView(annotations, location)
                : ReadAdoptedView(annotations, location);
        }

        RefuseDangling(annotations);
        Expected($"'entity' or 'view' after '{keyword.Text}'");
        SkipRestOfBlock();

        return null;
    }

    private CreateEntity? ReadCreatedEntity(
        IReadOnlyList<Annotation> annotations,
        LocationInfo location,
        string verb
    )
    {
        if (ReadEntityName() is not { } entity)
        {
            return null;
        }

        EntityRulePlacement.ReportOldEntityAnnotations(
            _tokens,
            annotations,
            $"{verb} entity {entity.Name}"
        );

        var declared = ReadEntityAnnotations(annotations, entity, OldRuleSite.Declaration);

        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' to open the entity body"))
        {
            SkipRestOfBlock();

            return null;
        }

        var (members, rules) = ReadCreatedMembers(entity.Name);
        ExpectClosingBrace("the entity body");

        var ruleTarget = new AnnotationTarget(DeclarationKind.Entity, entity.Name)
        {
            IsRuleBlock = true,
        };

        var fromRules = DeclarationAnnotations.Read(_tokens, rules, ruleTarget);

        var ownProperties = members
            .Select(x => x.Parsed)
            .OfType<ValueMember>()
            .Select(x => x.Property)
            .ToList();

        var ownReferences = members
            .Select(x => x.Parsed)
            .OfType<ReferenceMember>()
            .Select(x => x.Reference)
            .ToList();

        EntityRulePlacement.RefuseSingleOwnMemberRules(
            _tokens,
            entity.Name,
            rules,
            ownProperties,
            ownReferences,
            allowUnnamedChecks: true
        );

        return new CreateEntity(
            entity,
            declared.Table,
            declared.Schema,
            new EquatableArray<ConstraintModel>([
                .. declared.Constraints,
                .. fromRules.Constraints,
            ]),
            new EquatableArray<MigrationMember>([.. members]),
            location
        )
        {
            Indexes = new EquatableArray<IndexModel>([.. declared.Indexes, .. fromRules.Indexes]),
            Policies = new EquatableArray<PolicyModel>([
                .. declared.Policies,
                .. fromRules.Policies,
            ]),
        };
    }

    // "session" name ":" Type annotations ";", as a schema writes it.
    private SessionDeclaration? ReadSession()
    {
        if (SessionSyntax.Read(_tokens, inBlock: _blockDepth > 0) is not { } session)
        {
            return null;
        }

        var target = new AnnotationTarget(DeclarationKind.SessionValue, session.Name.Text);
        DeclarationAnnotations.Read(_tokens, session.Annotations, target);

        return SessionDeclaration.Of(session, _tokens);
    }

    // [ "@pure" ] "function" name "(" parameters ")" ":" Type "=" targets ";", as a schema writes it. A migration has no 'alias'.
    private DatabaseFunction? ReadFunction(IReadOnlyList<Annotation> annotations)
    {
        RefuseDangling([.. annotations.Where(x => !FunctionAnnotations.IsOfAFunction(x))]);
        var names = new ModuleNames(new([]), new([]), new([]));

        var declaration = FunctionSyntax.Read(
            _tokens,
            names,
            inBlock: _blockDepth > 0,
            isMigration: true,
            bodyRefusal: "a migration declares functions of the database alone; one with a body is written where it is called, so no migration knows of it"
        );

        return
            declaration is { OfTheDatabase.IsBroken: false }
            && FunctionAnnotations.Apply(_tokens, annotations, declaration) is { } function
            ? function
            : null;
    }

    private (List<MigrationMember> Members, List<Annotation> Rules) ReadCreatedMembers(
        string entity
    )
    {
        var members = new List<MigrationMember>();
        var rules = new List<Annotation>();
        var hasRules = false;

        while (true)
        {
            if (_tokens.StartsNewLine && _tokens.StartsStatement())
            {
                return (members, rules);
            }

            if (_tokens.Current.Kind == TokenKind.Comma)
            {
                _tokens.Report(ItemEnd.Comma(_tokens.FilePath, _tokens.Current));
                _tokens.Advance();

                continue;
            }

            var annotations = AnnotationReader.Read(_tokens);

            if (_tokens.Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                RefuseDangling(annotations);

                return (members, rules);
            }

            if (EntityRulePlacement.StartsRulesBlock(_tokens))
            {
                RefuseDangling(annotations);
                EntityRulePlacement.ReadRulesBlock(_tokens, entity, hasRules, rules);
                hasRules = true;

                continue;
            }

            if (hasRules && _tokens.Current.Kind == TokenKind.Identifier)
            {
                _tokens.Report(
                    DiagnosticDescriptors.MemberAfterRulesBlock,
                    _tokens.LocationOf(_tokens.Current),
                    _tokens.Current.Text,
                    entity
                );
            }

            if (ReadMember(entity, annotations) is { } member)
            {
                members.Add(member);
            }
        }
    }

    // "alter" ( "module" Name annotations … | annotations "entity" … )
    private StructuralStatement? ReadAlter()
    {
        var keyword = _tokens.Advance();
        var location = _tokens.LocationOf(keyword);
        var annotations = AnnotationReader.ReadInFront(_tokens, isInChange: true);

        if (ExtensionWord.StartsAt(_tokens))
        {
            RefuseDangling(annotations);

            return ReadExtensionSchema(keyword.Text, location);
        }

        if (_tokens.IsKeyword("module"))
        {
            _tokens.Advance();

            return ReadAlteredModule(annotations, location);
        }

        if (_tokens.IsKeyword("entity"))
        {
            _tokens.Advance();

            return ReadAlteredEntity(annotations, location);
        }

        if (_tokens.IsKeyword("view"))
        {
            return ReadView(annotations, location, isNew: false);
        }

        if (_tokens.IsKeyword("function"))
        {
            return ReadFunction(annotations) is { } function
                ? new AlterFunction(function, location)
                : null;
        }

        RefuseDangling(annotations);

        if (_tokens.IsKeyword("session"))
        {
            return ReadSession() is { } session ? new AlterSession(session, location) : null;
        }

        Expected("'module', 'entity', 'view', 'session' or 'function' after 'alter'");
        SkipRestOfBlock();

        return null;
    }

    private AlterModule? ReadAlteredModule(
        IReadOnlyList<Annotation> annotations,
        LocationInfo location
    )
    {
        if (ReadModuleName() is not { } module)
        {
            return null;
        }

        var after = AnnotationReader.ReadOnSameLine(_tokens);
        var declared = new LineAnnotations(annotations, after);
        var schema = ReadModuleSchema(declared.All, module);
        declared.ReportOldPlace(_tokens, "'module'", x => $"alter module {module.Name}{x}");

        if (!_tokens.Accept(TokenKind.LeftBrace))
        {
            ExpectEnd();

            return new AlterModule(module, schema, RemovesSchema: false, location);
        }

        if (!ReadRemovedSchema())
        {
            SkipPastBlock();

            return null;
        }

        ExpectClosingBrace("the module body");

        if (schema is not null)
        {
            RefuseSetAndRemoved("@schema", module);
        }

        return new AlterModule(module, schema, RemovesSchema: true, location);
    }

    // 'remove @schema;', the one thing the block of a module holds.
    private bool ReadRemovedSchema()
    {
        if (!_tokens.IsKeyword("remove") || _tokens.Peek.Kind != TokenKind.Parameter)
        {
            Expected("'remove @schema'");

            return false;
        }

        var remove = _tokens.Advance();
        var removed = AnnotationReader.Read(_tokens);

        // None is left of one that is already reported.
        if (removed.Count == 0)
        {
            return false;
        }

        if (removed is not [{ Text: "@" + AnnotationCatalog.Schema }])
        {
            _tokens.Report(
                DiagnosticDescriptors.MigrationSyntaxError,
                _tokens.LocationOf(remove),
                $"expected 'remove @schema' but found '{remove.Text}'"
            );

            return false;
        }

        ExpectEndInBlock();

        return true;
    }

    private AlterEntity? ReadAlteredEntity(
        IReadOnlyList<Annotation> annotations,
        LocationInfo location
    )
    {
        if (ReadEntityName() is not { } entity)
        {
            return null;
        }

        var declared = ReadEntityAnnotations(annotations, entity, OldRuleSite.Change);

        foreach (var constraint in declared.Constraints)
        {
            _tokens.Report(
                DiagnosticDescriptors.MigrationSyntaxError,
                constraint.Location,
                "only '@table' goes before 'alter entity'; 'primary', 'unique' and 'check' are changed by 'add' and "
                    + "'remove'"
            );
        }

        foreach (var index in declared.Indexes)
        {
            _tokens.Report(
                DiagnosticDescriptors.MigrationSyntaxError,
                index.Location,
                "only '@table' goes before 'alter entity'; an index is changed by 'add' and 'remove'"
            );
        }

        foreach (var policy in declared.Policies)
        {
            _tokens.Report(
                DiagnosticDescriptors.MigrationSyntaxError,
                policy.Location,
                "only '@table' goes before 'alter entity'; a policy is changed by 'add' and 'remove'"
            );
        }

        if (ReadEntityChanges(entity.Name) is not { } changes)
        {
            return null;
        }

        if ((declared.Table ?? declared.Schema) is not null && changes.Any(x => x is RemoveTable))
        {
            RefuseSetAndRemoved("@table", entity);
        }

        return new AlterEntity(
            entity,
            declared.Table,
            declared.Schema,
            new EquatableArray<MemberChange>([.. changes]),
            location
        );
    }

    // ("{" { change } "}" | ";" | new line | "}" | EOF), or null once what stands instead is skipped.
    private List<MemberChange>? ReadEntityChanges(string entity)
    {
        if (_tokens.Current.Kind == TokenKind.LeftBrace)
        {
            _tokens.Advance();
            var changes = ReadChanges(entity);
            ExpectClosingBrace("the entity body");

            return changes;
        }

        if (
            _tokens.Accept(TokenKind.Semicolon)
            || _tokens.Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile
            || _tokens.StartsNewLine
        )
        {
            return [];
        }

        if (_blockDepth > 0 && _tokens.Current.Kind == TokenKind.Comma)
        {
            _tokens.Report(ItemEnd.Comma(_tokens.FilePath, _tokens.Current));
            _tokens.Advance();

            return [];
        }

        if (StartsNext())
        {
            _tokens.Report(
                ItemEnd.MissingSeparator(_tokens.FilePath, _tokens.Previous, _tokens.Current)
            );

            return [];
        }

        _tokens.Expect(TokenKind.LeftBrace, "'{' or a new line after the entity name");
        SkipRestOfBlock();

        return null;
    }

    private StructuralStatement? ReadRename()
    {
        var keyword = _tokens.Advance();
        var location = _tokens.LocationOf(keyword);

        if (ReadKind("rename") is not { } kind)
        {
            return null;
        }

        if (ReadDeclarationName(kind) is not { } from)
        {
            return null;
        }

        if (!ReadTo())
        {
            SkipRestOfBlock();

            return null;
        }

        if (ReadDeclarationName(kind) is not { } to)
        {
            return null;
        }

        ExpectEnd();

        return kind == DeclarationKind.Module
            ? new RenameModule(from, to, location)
            : new RenameEntity(from, to, location);
    }

    private StructuralStatement? ReadDisposal()
    {
        var keyword = _tokens.Advance();
        var location = _tokens.LocationOf(keyword);

        if (ExtensionWord.StartsAt(_tokens))
        {
            return ReadExtensionDisposal(keyword.Text, location);
        }

        if (keyword.Text == "drop" && _tokens.IsKeyword("view"))
        {
            return ReadDroppedView(location);
        }

        if (keyword.Text == "drop" && _tokens.IsKeyword("session"))
        {
            return ReadDroppedSession(location);
        }

        if (keyword.Text == "drop" && _tokens.IsKeyword("function"))
        {
            return ReadDroppedFunction(location);
        }

        if (ReadKind(keyword.Text) is not { } kind || ReadDeclarationName(kind) is not { } name)
        {
            return null;
        }

        ExpectEnd();

        return keyword.Text switch
        {
            "keep" => new KeepDeclaration(kind, name, location),
            "restore" => new RestoreDeclaration(kind, name, location),
            _ => new DropDeclaration(kind, name, location),
        };
    }

    private DropSession? ReadDroppedSession(LocationInfo location)
    {
        _tokens.Advance(); // 'session'

        if (ReadMemberName() is not { } name)
        {
            return null;
        }

        ExpectEnd();

        return new DropSession(name.Name, location);
    }

    private DropFunction? ReadDroppedFunction(LocationInfo location)
    {
        _tokens.Advance(); // 'function'

        if (ReadMemberName() is not { } name)
        {
            return null;
        }

        ExpectEnd();

        return new DropFunction(name.Name, location);
    }

    private Declare? ReadDeclare()
    {
        var keyword = _tokens.Advance();

        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' after 'declare'"))
        {
            SkipRestOfBlock();

            return null;
        }

        var changes = ReadBlock(ReadDeclaredChange);
        ExpectClosingBraceOf("'declare'");

        if (!_tokens.IsKeyword("run"))
        {
            Expected("'run' after 'declare { … }'");
            SkipRestOfBlock();

            return null;
        }

        _tokens.Advance();

        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' after 'run'"))
        {
            SkipRestOfBlock();

            return null;
        }

        var run = ReadBlock(ReadRunStatement);
        ExpectClosingBrace("'run'");

        return new Declare(
            new EquatableArray<StructuralStatement>([.. changes]),
            new EquatableArray<RunStatement>([.. run]),
            _tokens.LocationOf(keyword)
        );
    }

    private List<TStatement> ReadBlock<TStatement>(System.Func<TStatement?> read)
        where TStatement : ChangeStatement
    {
        var statements = new List<TStatement>();
        _blockDepth++;

        try
        {
            while (_tokens.Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile))
            {
                if (_tokens.Current.Kind == TokenKind.Comma)
                {
                    _tokens.Report(ItemEnd.Comma(_tokens.FilePath, _tokens.Current));
                    _tokens.Advance();

                    continue;
                }

                if (read() is { } statement)
                {
                    statements.Add(statement);
                }
            }
        }
        finally
        {
            _blockDepth--;
        }

        return statements;
    }

    private StructuralStatement? ReadDeclaredChange()
    {
        RefuseDangling(AnnotationReader.ReadInFront(_tokens));

        switch (_tokens.Current.Kind == TokenKind.Identifier ? _tokens.Current.Text : null)
        {
            case "create":
                return Declared(ReadCreate());
            case "external":
                return ReadWhole(EntityOrigin.External);
            case "adopt":
                return ReadWhole(EntityOrigin.Adopted);
            case "alter":
                return Declared(ReadAlter());
            case "rename":
                return ReadRename();
            case "keep" or "restore" or "drop":
                return Declared(ReadDisposal());
        }

        if (_tokens.Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile))
        {
            Expected("'create', 'alter', 'rename', 'keep', 'restore' or 'drop' in 'declare'");
            SkipUnexpectedStatement();
        }

        return null;
    }

    // 043: what 'declare' holds changes the schema and runs nothing, so an extension has no place in it.
    private StructuralStatement? Declared(StructuralStatement? statement)
    {
        if (statement is not ExtensionStatement extension)
        {
            return statement;
        }

        _tokens.Report(
            DiagnosticDescriptors.MigrationSyntaxError,
            extension.Location,
            "a statement about an extension is not part of 'declare'; write it on its own"
        );

        return null;
    }

    private RunStatement? ReadRunStatement()
    {
        if (StartsDatabaseStatement())
        {
            return ReadDatabaseSql();
        }

        if (_tokens.IsKeyword(SqlBlockHeader.Keyword))
        {
            return ReadSql();
        }

        if (_tokens.IsKeyword("todo"))
        {
            return ReadTodo();
        }

        Expected("'sql' or 'todo' in 'run'");
        SkipUnexpectedStatement();

        return null;
    }

    private DeclarationKind? ReadKind(string verb)
    {
        if (_tokens.IsKeyword("module") || _tokens.IsKeyword("entity"))
        {
            return _tokens.Advance().Text == "module"
                ? DeclarationKind.Module
                : DeclarationKind.Entity;
        }

        Expected($"'module' or 'entity' after '{verb}'");
        SkipRestOfBlock();

        return null;
    }

    private bool ReadTo()
    {
        if (_tokens.IsKeyword("to"))
        {
            _tokens.Advance();

            return true;
        }

        Expected("'to'");

        return false;
    }

    private DeclarationName? ReadDeclarationName(DeclarationKind kind) =>
        kind == DeclarationKind.Module ? ReadModuleName() : ReadEntityName();

    private DeclarationName? ReadModuleName()
    {
        if (_tokens.Current.Kind != TokenKind.Identifier || (_tokens.StartsNewLine && StartsNext()))
        {
            Expected("a module name");
            SkipRestOfBlock();

            return null;
        }

        var name = _tokens.Advance();

        return new DeclarationName(null, name.Text, _tokens.LocationOf(name));
    }

    // Name := [ module "." ] identifier
    private DeclarationName? ReadEntityName(string kind = "an entity")
    {
        var first = _tokens.Current;

        if (first.Kind == TokenKind.Identifier && !(_tokens.StartsNewLine && StartsNext()))
        {
            _tokens.Advance();

            if (!_tokens.Accept(TokenKind.Dot))
            {
                return new DeclarationName(null, first.Text, _tokens.LocationOf(first));
            }

            if (_tokens.Current.Kind == TokenKind.Identifier)
            {
                var name = _tokens.Advance();

                return new DeclarationName(first.Text, name.Text, LocationBetween(first, name));
            }
        }

        Expected($"{kind} name");
        SkipRestOfBlock();

        return null;
    }

    private string? ReadModuleSchema(
        IReadOnlyList<Annotation> annotations,
        DeclarationName module
    ) =>
        DeclarationAnnotations
            .Read(_tokens, annotations, new AnnotationTarget(DeclarationKind.Module, module.Name))
            .Schema;

    // Those in front of 'entity', which is their place, and any after the name, which are refused; 'table' is applied.
    private DeclaredAnnotations ReadEntityAnnotations(
        IReadOnlyList<Annotation> annotations,
        DeclarationName entity,
        OldRuleSite site
    )
    {
        var afterName = AnnotationReader.ReadAfterName(_tokens, $"entity {entity.Name}", site);

        // 'alter entity' takes no rule and no member: what is one of them after its name is refused already, and nothing
        // else is said of it.
        if (site == OldRuleSite.Change)
        {
            afterName.RemoveAll(x =>
                x.Cursor == AnnotationCursor.None
                && (RuleNaming.IsEntityRule(x.Name) || AnnotationCatalog.IsOfAMember(x.Name))
            );
        }

        return DeclarationAnnotations.Read(
            _tokens,
            [.. annotations, .. afterName],
            new AnnotationTarget(DeclarationKind.Entity, entity.Name)
        );
    }

    private LocationInfo LocationBetween(Token first, Token last) =>
        TokenLocation.Between(_tokens.FilePath, first, last);

    // One statement that gives a name and takes it away says nothing.
    private void RefuseSetAndRemoved(string annotation, DeclarationName declaration) =>
        _tokens.Report(
            DiagnosticDescriptors.MigrationSyntaxError,
            declaration.Location,
            $"'{declaration.Name}' is given a '{annotation}' that the same statement removes; write one of the two"
        );

    private void RefuseDangling(IReadOnlyList<Annotation> annotations)
    {
        foreach (var annotation in annotations)
        {
            _tokens.Report(AnnotationPlacement.Dangling(annotation));
        }
    }

    private void Expected(string what) =>
        _tokens.Error($"expected {what} but found '{TokenStream.Describe(_tokens.Current)}'");

    // Ends a migration statement (090): accepts ';', a new line, '}', or EOF; reports ORM655 between two on one line,
    // and ORM656 for ',' inside '{ … }' blocks such as 'declare { … }' and 'run { … }'.
    private void ExpectEnd() => _tokens.EndsItem(inBlock: _blockDepth > 0, startsNext: StartsNext);

    // Ends an item inside '{ … }' (members of create/adopt/external entity, changes of alter entity, alter module).
    private void ExpectEndInBlock() => _tokens.EndsItem(inBlock: true, startsNext: StartsNext);

    // A statement that ends in '}' is still an item (090): another statement on the same line requires ';'.
    private void ExpectClosingBrace(string of)
    {
        if (ExpectClosingBraceOf(of))
        {
            ExpectEnd();
        }
    }

    private bool ExpectClosingBraceOf(string of) =>
        _tokens.Expect(TokenKind.RightBrace, $"'}}' to close {of}");

    // Whether a statement, a change or a member starts here. An annotation says so on a line of its own alone: after a
    // type, on its line, it is what is written in the wrong place.
    private bool StartsNext() =>
        _tokens.Current.Kind switch
        {
            TokenKind.Parameter => _tokens.StartsNewLine,
            TokenKind.Identifier => _tokens.Peek.Kind == TokenKind.Colon
                || _tokens.StartsItem()
                || ChangeWords.Contains(_tokens.Current.Text)
                || EntityRulePlacement.StartsRulesBlock(_tokens),
            _ => false,
        };

    // Advances past an unexpected token at the start of a statement or change, then skips the rest of that statement.
    private void SkipUnexpectedStatement()
    {
        if (_tokens.Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
        {
            return;
        }

        if (_tokens.Accept(TokenKind.Semicolon))
        {
            return;
        }

        var kind = _tokens.Advance().Kind;

        if (kind == TokenKind.LeftBrace)
        {
            SkipPastBlock();

            return;
        }

        SkipRestOfBlock();
    }

    // Past the next ';', the end of the current line (when outside braces), or the block that opens on this line, and
    // no further than the '}' of the block around. The 'run' block of a 'declare' goes with it.
    private void SkipRestOfBlock()
    {
        var stopLine = _tokens.Position > 0 ? _tokens.Previous.EndLine : _tokens.Current.Line;
        var depth = 0;

        while (!_tokens.IsAtEnd)
        {
            var kind = _tokens.Current.Kind;

            if (depth == 0 && (kind == TokenKind.RightBrace || _tokens.Current.Line > stopLine))
            {
                return;
            }

            _tokens.Advance();

            if (kind == TokenKind.LeftBrace)
            {
                depth++;
            }
            else if (kind == TokenKind.RightBrace && --depth == 0 && !StartsRunBlock())
            {
                _tokens.Accept(TokenKind.Semicolon);

                return;
            }
            else if (kind == TokenKind.Semicolon && depth == 0)
            {
                return;
            }
        }
    }

    private bool StartsRunBlock() =>
        _tokens.IsKeyword("run") && _tokens.Peek.Kind == TokenKind.LeftBrace;

    // Past the '}' of the block that is open, and past what it holds.
    private void SkipPastBlock()
    {
        var depth = 1;

        while (!_tokens.IsAtEnd && depth > 0)
        {
            var kind = _tokens.Advance().Kind;

            depth += kind switch
            {
                TokenKind.LeftBrace => 1,
                TokenKind.RightBrace => -1,
                _ => 0,
            };
        }

        _tokens.Accept(TokenKind.Semicolon);
    }

    // The shared parsers report syntax as that of a schema; in a migration it is ORM230.
    private static DiagnosticInfo AsOfAMigration(DiagnosticInfo diagnostic) =>
        diagnostic.Descriptor == DiagnosticDescriptors.SyntaxError
            ? diagnostic with
            {
                Descriptor = DiagnosticDescriptors.MigrationSyntaxError,
            }
            : diagnostic;
}
