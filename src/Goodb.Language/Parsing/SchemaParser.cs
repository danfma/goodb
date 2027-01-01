using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Composition;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.TypeExtensions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Result of parsing one GoodbQL schema file.</summary>
/// <param name="ModuleName">The declared module name (or <c>Goodb.Generated</c> when omitted).</param>
/// <param name="Entities">The parsed entities.</param>
/// <param name="Diagnostics">Syntax/type diagnostics collected during parsing.</param>
/// <param name="ModuleSchema">The database schema that <c>@schema("…")</c> gives the module, or none.</param>
/// <param name="LeavesMembersOut">
/// Whether something of the file is left out for naming an alias or a trait that is reported where it is declared (035).
/// </param>
internal readonly record struct ParseResult(
    string ModuleName,
    IReadOnlyList<EntityModel> Entities,
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    string? ModuleSchema = null,
    bool LeavesMembersOut = false
)
{
    /// <summary>The declarations that an <c>ORM105</c> writes anew.</summary>
    public IReadOnlyList<RemovedFormSuggestion> Suggestions { get; init; } = [];

    /// <summary>The functions of the database that the file declares (042).</summary>
    public IReadOnlyList<DatabaseFunction> Functions { get; init; } = [];

    /// <summary>The functions that the file writes in GoodbQL (103).</summary>
    public IReadOnlyList<WrittenFunction> WrittenFunctions { get; init; } = [];

    /// <summary>The extensions of the database that the file declares (043).</summary>
    public IReadOnlyList<DatabaseExtension> Extensions { get; init; } = [];

    /// <summary>The types that the file gives computed members (106).</summary>
    public IReadOnlyList<TypeExtension> TypeExtensions { get; init; } = [];

    /// <summary>The custom scalars that the file declares.</summary>
    public IReadOnlyList<ScalarTypeModel> Scalars { get; init; } = [];

    /// <summary>The <c>record</c> declarations of the file (048).</summary>
    public IReadOnlyList<RecordModel> Records { get; init; } = [];

    /// <summary>The views that the file declares (099), without what they are read from.</summary>
    public IReadOnlyList<EntityModel> Views { get; init; } = [];

    /// <summary>Where the module is named; null when the file names none.</summary>
    public LocationInfo? ModuleLocation { get; init; }
}

/// <summary>
/// Hand-written recursive-descent parser for the GoodbQL schema grammar (FR-047): a module declaration, scalars and
/// entities whose members use a unified <c>name: [multi] Type[?];</c> form, with annotations after the type (038).
/// A member typed as a known value type is a property; otherwise it is a link. Members are required by default; a
/// trailing <c>?</c> makes them optional. The forms that annotations replaced are read too, so that each is one error
/// showing its new text.
/// </summary>
internal sealed class SchemaParser
{
    private enum DeclaredWord
    {
        Unknown,
        Entity,
        AbstractEntity,
        External,
        Trait,
        View,
        Scalar,
        Alias,
        Function,
    }

    // What each declaration begins with, which the parser reads by and a completion offers.
    private static readonly (string First, string Words, DeclaredWord Kind)[] Declarations =
    [
        ("entity", "entity", DeclaredWord.Entity),
        ("abstract", "abstract entity", DeclaredWord.AbstractEntity),
        ("external", "external entity", DeclaredWord.External),
        ("external", "external view", DeclaredWord.External),
        ("trait", "trait", DeclaredWord.Trait),
        ("view", "view", DeclaredWord.View),
        ("scalar", "scalar", DeclaredWord.Scalar),
        ("alias", "alias", DeclaredWord.Alias),
        ("function", "function", DeclaredWord.Function),
        // Read by 'RecordWord', which takes its former name too, and so of no kind here (055).
        (RecordWord.Record, RecordWord.Record, DeclaredWord.Unknown),
        // Told apart by what follows (043, 106), and so of no kind here.
        (ExtensionWord.Keyword, ExtensionWord.Keyword, DeclaredWord.Unknown),
        (
            ExtensionWord.Keyword,
            $"{DatabaseName.PostgreSql.Value}::{ExtensionWord.Keyword}",
            DeclaredWord.Unknown
        ),
    ];

    private readonly TokenStream _tokens;
    private readonly MemberParser _members;

    // For the old forms to suggest only what is taken.
    private readonly ConstraintAcceptance _takes;

    // It takes every member, and the keys of the entities referred to, so the old forms of an entity are reported when
    // the whole file has been read.
    private readonly EntityConstraintAcceptance _takesOverEntity;
    private readonly List<DiagnosticInfo> _diagnostics = [];

    // Feature 012 US4: custom scalar types declared so far (must precede their use). A member typed
    // with a scalar expands at parse time into a base-typed property carrying the scalar's constraints.
    private readonly Dictionary<string, ScalarTypeModel> _scalars = new(
        System.StringComparer.Ordinal
    );

    private readonly List<ScalarTypeModel> _declaredScalars = [];

    private readonly List<WaitingReport> _waiting = [];

    private readonly ModuleNames _names;

    private readonly BrokenTypeUses _brokenTypes = new();

    private readonly List<DatabaseFunction> _functions = [];
    private readonly List<WrittenFunction> _writtenFunctions = [];
    private readonly List<DatabaseExtension> _extensions = [];
    private readonly List<TypeExtension> _typeExtensions = [];
    private readonly EntityComposition _composition;
    private readonly FileImports _imports;
    private readonly CollectionMemberReader _collections;
    private readonly ValueCollectionDeclaration _values;
    private string _moduleName = ModuleNames.UnnamedModule;
    private readonly TableCollectionDeclaration _tables;
    private readonly RecordReader _recordReader;
    private readonly List<RecordModel> _records = [];
    private readonly List<EntityModel> _views = [];
    private string? _moduleSchema;
    private LocationInfo? _moduleLocation;

    // Past a token that starts no declaration, an annotation says nothing more about what is wrong.
    private bool _isLost;

    // The first token of the declaration being read, its annotations included.
    private Token _declarationStart;

    private SchemaParser(
        string filePath,
        string text,
        ModuleNames names,
        ConstraintAcceptance takes,
        EntityConstraintAcceptance takesOverEntity,
        ParserNames? said,
        AskedCursor? cursor,
        FileImports imports
    )
    {
        _tokens = new TokenStream(filePath, text, _diagnostics, cursor: cursor)
        {
            Said = said,
            DeclaresFunction = names.Functions.Contains,
        };

        _names = names;
        _members = new MemberParser(_tokens, _scalars, names, judgesSizes: true);
        _composition = new EntityComposition(_tokens, names, imports);
        _imports = imports;

        foreach (var imported in imports.Scalars)
        {
            _scalars[imported.Written] = imported.Scalar;
        }

        // A member of a scalar with two bases has no type to be judged by: its entity lacks it (131).
        foreach (var disputed in names.DisputedScalars)
        {
            _brokenTypes.DeclareBrokenScalar(disputed);
        }

        _values = new ValueCollectionDeclaration(_tokens, _scalars, imports);
        _tables = new TableCollectionDeclaration(_tokens, _scalars, imports);
        _recordReader = new RecordReader(_tokens);
        _collections = new CollectionMemberReader(_tokens, names, _scalars, _brokenTypes);
        _takes = takes;
        _takesOverEntity = takesOverEntity;
    }

    /// <summary>The words that this parser reads a declaration by, which <see cref="DeclarationWords"/> has too.</summary>
    internal static IEnumerable<string> DeclarationsBeginWith => Declarations.Select(x => x.First);

    private ParseResult ParseSchema()
    {
        var (moduleName, annotations) = ParseModuleClause();
        _moduleName = moduleName;
        var entities = new List<EntityModel>();

        while (!_tokens.IsAtEnd)
        {
            ParseDeclaration(annotations, entities);
            annotations = ReadInFront();
        }

        RefuseDangling(annotations);
        _recordReader.Attach(
            entities,
            _records,
            [.. _names.RecordModels.Where(x => x.Module == _moduleName)]
        );
        ReportWhatWaitsForTheEntities(entities);
        RefuseAmbiguousMembers(entities);

        return new ParseResult(
            moduleName,
            entities,
            _diagnostics,
            _moduleSchema,
            _brokenTypes.Count > 0 || _composition.ExtendsRefusedTrait
        )
        {
            ModuleLocation = _moduleLocation,
            Functions = _functions,
            WrittenFunctions = _writtenFunctions,
            Extensions = _extensions,
            TypeExtensions = _typeExtensions,
            Scalars = _declaredScalars,
            Records = _records,
            Views = _views,
            Suggestions = _tokens.Suggestions,
        };
    }

    // A member of a type that several declarations of other files may be: which one decides what the member is.
    private void RefuseAmbiguousMembers(List<EntityModel> entities)
    {
        for (var i = 0; i < entities.Count; i++)
        {
            var entity = entities[i];

            entities[i] = entity with
            {
                References = new EquatableArray<ReferenceModel>([
                    .. entity.References.Select(Refused),
                ]),
            };
        }

        for (var i = 0; i < _records.Count; i++)
        {
            var record = _records[i];

            _records[i] = record with
            {
                References = new EquatableArray<ReferenceModel>([
                    .. record.References.Select(Refused),
                ]),
            };
        }

        ReferenceModel Refused(ReferenceModel reference)
        {
            var ambiguous = _imports.Ambiguous.FirstOrDefault(x =>
                x.RefusesMembers
                && (x.Written == reference.TargetEntity || x.Written == reference.KeyType)
            );

            if (ambiguous is null)
            {
                return reference;
            }

            _tokens.Report(
                AmbiguousName.Told(
                    reference.TargetLocation,
                    reference.Name,
                    ambiguous.Written,
                    ambiguous.Modules
                )
            );

            return reference with
            {
                IsAmbiguous = true,
            };
        }
    }

    // The module of the file, unnamed where it declares none, and the annotations in front of what follows.
    private (string Name, List<Annotation> Annotations) ParseModuleClause()
    {
        var annotations = ReadInFront();

        if (!_tokens.IsKeyword("module"))
        {
            return (ModuleNames.UnnamedModule, annotations);
        }

        var name = ParseModule(annotations);

        return (name, ReadInFront());
    }

    private List<Annotation> ReadInFront()
    {
        _declarationStart = _tokens.Current;

        return AnnotationReader.ReadInFront(_tokens);
    }

    // module := 'module' name annotation* ';'
    // What is wrong with the declaration itself is the UnitParser's to say: it reads the same text.
    private string ParseModule(IReadOnlyList<Annotation> annotations)
    {
        _tokens.Advance(); // 'module'
        var (nameToken, name) = ReadModuleName();

        var removed = RemovedDatabaseName.Read(_tokens, most: 1);
        var after = AnnotationReader.ReadOnSameLine(_tokens);
        var written = new LineAnnotations(annotations, after);
        var target = new AnnotationTarget(DeclarationKind.Module, name);
        _moduleSchema = DeclarationAnnotations.Read(_tokens, written.All, target).Schema;

        if (removed is null)
        {
            written.ReportOldPlace(_tokens, "'module'", x => $"module {name}{x}");
        }
        else
        {
            _moduleSchema = removed.Names.Count > 0 ? removed.Names[0] : null;
            ReportRemoved(removed.Location, "db(…)", ReplacementText.OfModule(name, _moduleSchema));
        }

        _tokens.Accept(TokenKind.Semicolon);

        if (nameToken is { } named)
        {
            _tokens.Covered(named, _declarationStart);
        }

        return name;
    }

    // The name of the module with the token that writes it, which is none where no name follows 'module'.
    private (Token? Written, string Name) ReadModuleName()
    {
        if (!SchemaStatementBoundary.StartsModuleName(_tokens.Tokens, _tokens.Position))
        {
            return (null, ModuleNames.UnnamedModule);
        }

        _moduleLocation = _tokens.LocationOf(_tokens.Current);
        _tokens.Said?.Declare(_tokens.Current, NameKind.Module);
        var written = _tokens.Advance();

        return (written, written.Text);
    }

    private void ExpectAtCursor(string word)
    {
        if (_tokens.IsAtCursor)
        {
            _tokens.Asked?.Expects(new ExpectedWords([word]));
        }
    }

    // 'postgres::' opens a declaration of an extension and nothing else (043).
    private void ExpectExtensionWordAfterItsDatabase()
    {
        if (_tokens.Asked is not null && ExtensionWord.AwaitsItsWord(_tokens))
        {
            _tokens.Asked.Expects(new ExpectedWords([ExtensionWord.Keyword]));

            // Read past, so that no other declaration is expected where the word stands.
            _tokens.Advance(); // 'postgres'
            _tokens.Advance(); // '::'
            _tokens.Advance(); // the cursor
        }
    }

    // Whether the line of the type at the cursor says '@primary'.
    private bool IsFollowedByPrimary()
    {
        var tokens = _tokens.Tokens;
        var primary = AnnotationCatalog.NameOf(ConstraintKind.Primary);

        for (var i = _tokens.Position + 1; !ItemEnd.IsNewLine(tokens[i - 1], tokens[i]); i++)
        {
            if (
                tokens[i].Kind is TokenKind.EndOfFile or TokenKind.RightBrace or TokenKind.Semicolon
            )
            {
                return false;
            }

            if (tokens[i].Kind == TokenKind.Parameter && tokens[i].Text == primary)
            {
                return true;
            }
        }

        return false;
    }

    // Whether 'by', with or without '?' in front, follows the word at the cursor.
    private bool IsFollowedByBy()
    {
        var next = _tokens.Peek.Kind == TokenKind.Question ? _tokens.PeekAt(2) : _tokens.Peek;

        return next is { Kind: TokenKind.Identifier, Text: "by" };
    }

    // What is expected is made only at the cursor, which a build never reaches.
    private void TakeTypeAtCursor(TypePlace place, WrittenMember? member = null)
    {
        if (_tokens.IsAtCursor)
        {
            _tokens.Asked?.Takes(new ExpectedType(place, [.. _scalars.Values]) { Member = member });
        }
    }

    private DeclaredWord DeclaredHere()
    {
        foreach (var (first, _, kind) in Declarations)
        {
            if (_tokens.IsKeyword(first))
            {
                return kind;
            }
        }

        return DeclaredWord.Unknown;
    }

    private void ParseDeclaration(List<Annotation> annotations, List<EntityModel> entities)
    {
        if (_tokens.IsAtCursor)
        {
            _tokens.Asked?.Expects(new ExpectedWords([.. Declarations.Select(x => x.Words)]));
        }

        ExpectExtensionWordAfterItsDatabase();

        var declared = DeclaredHere();

        if (declared == DeclaredWord.Entity)
        {
            AddEntity(ParseEntity(annotations, EntityKind.Concrete), entities);
        }
        else if (declared == DeclaredWord.AbstractEntity)
        {
            _tokens.Advance();
            ExpectAtCursor("entity");

            if (_tokens.IsKeyword("entity"))
            {
                AddEntity(ParseEntity(annotations, EntityKind.Abstract), entities);
            }
            else
            {
                RefuseDangling(annotations);
                _tokens.Error("expected 'entity' after 'abstract'");
            }
        }
        else if (declared == DeclaredWord.External)
        {
            ParseExternal(annotations, entities);
        }
        else if (declared == DeclaredWord.Trait)
        {
            AddEntity(ParseEntity(annotations, EntityKind.Trait), entities);
        }
        else if (declared == DeclaredWord.View)
        {
            ParseView(annotations);
        }
        else if (declared == DeclaredWord.Scalar)
        {
            ParseScalar(annotations);
        }
        else if (declared == DeclaredWord.Alias)
        {
            ParseAlias(annotations);
        }
        else if (declared == DeclaredWord.Function)
        {
            ParseFunction(annotations);
        }
        else if (TypeExtensionSyntax.StartsAt(_tokens))
        {
            ParseTypeExtension(annotations);
        }
        else if (ExtensionWord.StartsAt(_tokens))
        {
            ParseExtension(annotations);
        }
        else if (_tokens.IsKeyword("session"))
        {
            ParseSession(annotations);
        }
        else if (RecordWord.StartsAt(_tokens))
        {
            ParseRecord(annotations);
        }
        else if (
            DeclarationWords.StartsUnit(_tokens.Current, _tokens.Peek)
            || (_tokens.IsKeyword("stream") && _tokens.Peek.Kind == TokenKind.Cursor)
        )
        {
            // Nothing is declared by the removed 'command', which the UnitParser refuses.
            if (_tokens.IsKeyword("command"))
            {
                RefuseDangling(annotations, allowsArguments: false);
            }

            // Units (queries/mutations) share the unified .goql file; they are owned by the UnitParser, which
            // refuses their annotations. Skip their balanced { … } body here.
            SkipUnitDeclaration();
        }
        else
        {
            // The UnitParser reads the same text, and says what stands where no declaration does.
            RefuseDangling(annotations);
            _tokens.Advance();
            _isLost = true;
        }
    }

    // external := annotation* 'external' ('entity' | 'view') …, which maps a table (049) or a view (099) that this project
    // does not manage.
    private void ParseExternal(List<Annotation> annotations, List<EntityModel> entities)
    {
        var word = _tokens.Advance(); // 'external'

        if (_tokens.IsAtCursor)
        {
            _tokens.Asked?.Expects(new ExpectedWords(["entity", "view"]));
        }

        if (_tokens.IsKeyword("entity") || _tokens.IsKeyword("view"))
        {
            AddEntity(ParseEntity(annotations, EntityKind.Concrete, isExternal: true), entities);

            return;
        }

        RefuseDangling(annotations);

        _tokens.Report(
            DiagnosticDescriptors.ExternalWithoutEntity,
            _tokens.LocationOf(word),
            "write 'external entity Name { … }' or 'external view Name { … }'"
        );

        // What was meant to be external is left out, with whatever it holds.
        SkipUnitDeclaration();
    }

    // view := annotation* 'view' name '{' query '}' (099). The UnitParser reads the same text, the query among it, and
    // says what is wrong with it; here only its name and its annotations are read.
    private void ParseView(IReadOnlyList<Annotation> annotations)
    {
        _tokens.Advance(); // 'view'

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            RefuseDangling(annotations, allowsArguments: false);

            return;
        }

        var nameToken = _tokens.Advance();
        _tokens.Said?.Declare(nameToken, NameKind.Entity);

        var declared = DeclarationAnnotations.Read(
            _tokens,
            annotations,
            new AnnotationTarget(DeclarationKind.View, nameToken.Text)
        );

        var indexes = ViewRulesBlock.ReadPast(_tokens, nameToken.Text, declared.IsMaterialized);
        _tokens.Covered(nameToken, _declarationStart);

        _views.Add(
            new EntityModel(
                nameToken.Text,
                new EquatableArray<PropertyModel>([]),
                new EquatableArray<ReferenceModel>([]),
                declared.Table,
                Extends: new EquatableArray<string>([]),
                Constraints: new EquatableArray<ConstraintModel>([]),
                SchemaOverride: declared.Schema,
                NameLocation: _tokens.LocationOf(nameToken)
            )
            {
                Module = _moduleName,
                View = new ViewModel(Query: null) { IsMaterialized = declared.IsMaterialized },
                Indexes = indexes,
            }
        );
    }

    // record := 'record' name ['extending' name, …] '{' member* '}'
    private void ParseRecord(IReadOnlyList<Annotation> annotations)
    {
        RecordWord.Take(_tokens);

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error("expected a record name after 'record'");

            return;
        }

        var nameToken = _tokens.Advance();
        var name = nameToken.Text;
        _tokens.Said?.Declare(nameToken, NameKind.Record);

        var written = $"record {name}";
        var afterName = AnnotationReader.ReadAfterName(_tokens, written, OldRuleSite.None);
        var extends = ParseExtends(_composition.TraitsOfThisFile);
        afterName.AddRange(AnnotationReader.ReadAfterName(_tokens, written, OldRuleSite.None));
        _recordReader.RefuseAnnotations(name, [.. annotations, .. afterName]);

        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' to open the record body"))
        {
            return;
        }

        var members = new EntityMembers { Declaration = $"record {name}", IsRecord = true };
        ParseEntityBody(name, members, entityTarget: null);
        _tokens.Expect(TokenKind.RightBrace, "'}' to close the record body");
        _tokens.Covered(nameToken, _declarationStart);

        // As a trait does, a record extends traits alone. One that extends nothing is its own members, each of which
        // its rules judge, two of one name among them.
        var composed =
            extends.Count == 0
                ? members
                : _composition.Compose(
                    name,
                    EntityKind.Trait,
                    nameToken,
                    extends,
                    members,
                    _moduleName,
                    "a record",
                    ofThisFileAlone: true
                );

        _records.Add(
            _recordReader.Declare(name, _tokens.LocationOf(nameToken), composed) with
            {
                Module = _moduleName,
            }
        );
    }

    /// <summary>
    /// Skips a foreign top-level unit declaration (<c>query</c>/<c>mutation</c>/<c>command</c>) that lives in
    /// the same unified <c>.goql</c> file: advances past its balanced <c>{ … }</c> body. Balances nested braces
    /// so shapes (<c>select { … }</c>) don't terminate the skip early.
    /// </summary>
    private void SkipUnitDeclaration()
    {
        var depth = 0;

        while (!_tokens.IsAtEnd)
        {
            if (_tokens.Current.Kind == TokenKind.LeftBrace)
            {
                depth++;
            }
            else if (_tokens.Current.Kind == TokenKind.RightBrace)
            {
                _tokens.Advance();
                if (depth <= 1)
                {
                    return;
                }

                depth--;
                continue;
            }

            _tokens.Advance();
        }
    }

    private void ParseFunction(IReadOnlyList<Annotation> annotations)
    {
        RefuseDangling(
            annotations,
            new AnnotationTarget(DeclarationKind.Function, "function"),
            allowsArguments: false
        );

        if (FunctionSyntax.Read(_tokens, _names, start: _declarationStart) is not { } declaration)
        {
            return;
        }

        if (FunctionAnnotations.Apply(_tokens, annotations, declaration) is { } function)
        {
            _functions.Add(function);
        }

        if (declaration.Written is { } written)
        {
            _writtenFunctions.Add(written);
        }
    }

    // 'extension' type '{' … '}' (106)
    private void ParseTypeExtension(IReadOnlyList<Annotation> annotations)
    {
        RefuseDangling(annotations, allowsArguments: false);

        if (TypeExtensionSyntax.Read(_tokens, _names) is { } extension)
        {
            _typeExtensions.Add(extension);
        }
    }

    // extension := 'postgres' '::' 'extension' name annotation* ';'
    private void ParseExtension(IReadOnlyList<Annotation> annotations)
    {
        RefuseDangling(annotations, allowsArguments: false);
        var (named, after) = ExtensionWord.ReadDeclaration(_tokens);
        var label = named is { } read ? read.Name.Value : "…";
        var schema = ExtensionWord.ReadSchema(_tokens, label, after, out var isRefused);

        if (named is not { } extension || isRefused)
        {
            return;
        }

        var declared =
            schema ?? DatabaseIdentifier.Read(DatabaseExtension.DefaultSchema, out _)!.Value;

        _extensions.Add(new DatabaseExtension(extension.Name, declared, extension.Location));
    }

    // What an alias stands for is read before any file is (035); here only its syntax and annotations are judged.
    private void ParseAlias(IReadOnlyList<Annotation> annotations)
    {
        var alias = AliasSyntax.Read(_tokens);

        if (alias is not null)
        {
            _tokens.Covered(alias.Name, _declarationStart);
        }

        var target = new AnnotationTarget(DeclarationKind.Alias, alias?.Name.Text ?? "…");
        DeclarationAnnotations.Read(_tokens, [.. annotations, .. alias?.Annotations ?? []], target);
    }

    // What the value is is judged over every file (041); here only its syntax and annotations are.
    private void ParseSession(IReadOnlyList<Annotation> annotations)
    {
        var session = SessionSyntax.Read(
            _tokens,
            _tokens.Asked is null ? null : new ExpectedType(TypePlace.SessionValue, [])
        );

        if (session is not null)
        {
            _tokens.Said?.DeclaresSessionValue(session.Name);

            if (session.Type is { } type)
            {
                _tokens.Said?.Type(type);
            }

            _tokens.Covered(session.Name, _declarationStart);
        }

        var target = new AnnotationTarget(DeclarationKind.SessionValue, session?.Name.Text ?? "…");

        foreach (var annotation in annotations)
        {
            _tokens.Report(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                annotation.Location,
                FunctionAnnotations.IsOfAFunction(annotation)
                    ? AnnotationPlacement.OfFunctionsAlone
                    : $"'@{annotation.Name}' goes after the type of the session value"
            );
        }

        DeclarationAnnotations.Read(_tokens, session?.Annotations ?? [], target);
    }

    // entity := annotation* (['abstract'] 'entity' | 'trait') name ['extending' name, …] '{' member* '}'
    // An external view declares its members as an entity does (099).
    private EntityModel? ParseEntity(
        IReadOnlyList<Annotation> annotations,
        EntityKind kind,
        bool isExternal = false
    )
    {
        var word = _tokens.Advance().Text; // 'entity', 'trait' or 'view'
        var isView = word == "view";

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            var article = kind == EntityKind.Trait || isView ? "a" : "an";
            _tokens.Error($"expected {article} {word} name after '{word}'");

            return null;
        }

        var nameToken = _tokens.Advance();
        var name = nameToken.Text;
        _tokens.Said?.Declare(
            nameToken,
            kind == EntityKind.Trait ? NameKind.Trait : NameKind.Entity
        );

        MemberNamesInAnnotations.Say(_tokens.Said, annotations, name, isOfEntity: true);

        var brokenBefore = _brokenTypes.Count;
        var written = $"{kind.Noun()} {name}";
        var afterName = AnnotationReader.ReadAfterName(_tokens, written, OldRuleSite.Declaration);
        ExpectAtCursor("extending");
        var extends = ParseExtends();
        var bases = extends.Select(x => x.Name).ToList();

        afterName.AddRange(
            AnnotationReader.ReadAfterName(_tokens, written, OldRuleSite.Declaration)
        );

        MemberNamesInAnnotations.Say(_tokens.Said, afterName, name, isOfEntity: true);

        var entityTarget = new AnnotationTarget(kind.Declaration(), name);

        if (!isView)
        {
            EntityRulePlacement.ReportOldEntityAnnotations(_tokens, annotations, written);
        }

        var declared = DeclarationAnnotations.Read(
            _tokens,
            [.. annotations, .. afterName],
            isView
                ? new AnnotationTarget(DeclarationKind.View, name) { IsExternal = true }
                : entityTarget
        );

        // A trait is as new as annotations, so it never had a 'db(…)'.
        var (table, schema) =
            kind == EntityKind.Trait
                ? default
                : ParseRemovedTable(
                    name,
                    kind == EntityKind.Abstract,
                    [.. annotations, .. afterName]
                );

        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' to open the entity body"))
        {
            return null;
        }

        var bodyAt = _tokens.Position;
        var members = new EntityMembers { Declaration = $"{word} {name}" };
        members.Constraints.AddRange(declared.Constraints);
        members.Policies.AddRange(declared.Policies);
        members.Indexes.AddRange(declared.Indexes);
        ParseEntityBody(name, members, entityTarget);
        _tokens.Expect(TokenKind.RightBrace, "'}' to close the entity body");
        _tokens.Covered(nameToken, _declarationStart);

        if (isView)
        {
            ExternalViewRules.RefuseBases(_tokens, nameToken, bases);
            ExternalViewRules.RefuseBody(_tokens, name, bodyAt, members.References);
        }

        if (kind.CountsOnce())
        {
            members.DeclaredByTrait(name);
        }

        SchemaCallModules.NameOfLanguage(members, new LanguageCalls(_names.Functions.Contains));
        SchemaCallModules.Name(members, _moduleName);
        var composed = _composition.Compose(name, kind, nameToken, extends, members, _moduleName);

        var properties =
            kind != EntityKind.Concrete
                ? composed.Properties
                : composed.Properties.Select(x => SchemaCallModules.SeenFrom(x, _moduleName));

        var indexes =
            kind != EntityKind.Concrete
                ? composed.Indexes
                : composed.Indexes.Select(x => SchemaCallModules.SeenFrom(x, _moduleName));

        var model = new EntityModel(
            name,
            new EquatableArray<PropertyModel>([.. properties]),
            new EquatableArray<ReferenceModel>([.. composed.References]),
            declared.Table ?? table,
            Kind: kind,
            Extends: new EquatableArray<string>([.. bases]),
            Constraints: new EquatableArray<ConstraintModel>([.. composed.Constraints]),
            SchemaOverride: declared.Schema ?? schema,
            NameLocation: _tokens.LocationOf(nameToken)
        )
        {
            InheritedSessionReads = new EquatableArray<InheritedSessionReads>([
                .. composed.InheritedSessionReads,
            ]),
            LacksMembers = _brokenTypes.Count > brokenBefore || composed.LacksInheritedMembers,
            Policies = new EquatableArray<PolicyModel>([.. composed.Policies]),
            Module = _moduleName,
            IsExternal = isExternal,
            View = isView ? new ViewModel(Query: null) : null,
            Collections = new EquatableArray<TableCollectionModel>([.. composed.Collections]),
            Indexes = new EquatableArray<IndexModel>([.. indexes]),
        };

        var isDeclared = _composition.Declare(model);
        HoldReportsFor(model, members);

        return isDeclared ? model : null;
    }

    // The old forms of a refused trait are told as those of any other declaration.
    private void HoldReportsFor(EntityModel entity, EntityMembers members) =>
        _waiting.AddRange(members.Reports.Select(x => new WaitingReport(entity, x)));

    // Optional inheritance: `entity Y extending A, B { … }` (US5). Bases must be declared earlier.
    private List<ExtendedBase> ParseExtends(IReadOnlyList<string>? offered = null)
    {
        var extends = new List<ExtendedBase>();

        if (!_tokens.IsKeyword("extending"))
        {
            return extends;
        }

        _tokens.Advance();

        do
        {
            if (_tokens.IsAtCursor)
            {
                _tokens.Asked?.Takes(
                    new ExpectedBase(
                        offered ?? _composition.Extensible,
                        [.. extends.Select(x => x.Name)]
                    )
                );
            }
            else if (
                _tokens.Current.Kind == TokenKind.Identifier
                && _tokens.Peek.Kind == TokenKind.Dot
                && _tokens.PeekAt(2).Kind == TokenKind.Cursor
            )
            {
                _tokens.Asked?.Takes(
                    new ExpectedBase([], [.. extends.Select(x => x.Name)])
                    {
                        Module = _tokens.Current.Text,
                    }
                );
            }

            if (_tokens.Current.Kind != TokenKind.Identifier)
            {
                _tokens.Error("expected a base entity name after 'extending'");

                break;
            }

            var named = _tokens.AdvanceTypeName();
            _tokens.Said?.Type(named);
            var written = named.Text;

            var meaning = _brokenTypes.ResolveRecording(_names, written);

            // A broken alias is no base at all; one of a collection is as unknown as its name.
            switch (meaning)
            {
                case AliasMeaning.None:
                case AliasMeaning.OfCollection:
                    extends.Add(new ExtendedBase(written, _tokens.LocationOf(named)));
                    break;
                case AliasMeaning.OfType alias:
                    extends.Add(new ExtendedBase(alias.Type, _tokens.LocationOf(named)));
                    break;
            }
        } while (_tokens.Accept(TokenKind.Comma));

        return extends;
    }

    // The `db("table")` or `db("schema", "table")` that '@table' replaced.
    private (string? Table, string? Schema) ParseRemovedTable(
        string entity,
        bool isAbstract,
        IReadOnlyList<Annotation> annotations
    )
    {
        if (RemovedDatabaseName.Read(_tokens, most: 2) is not { } removed)
        {
            return (null, null);
        }

        var table = removed.Names.Count > 0 ? removed.Names[removed.Names.Count - 1] : null;
        var schema = removed.Names.Count > 1 ? removed.Names[0] : null;

        var isNamedBefore = annotations.Any(x => x.Name == AnnotationCatalog.Table);

        ReportRemoved(
            removed.Location,
            "db(…)",
            ReplacementText.OfTable(entity, isAbstract, table, schema, isNamedBefore)
        );

        return (table, schema);
    }

    private void ParseEntityBody(
        string entity,
        EntityMembers members,
        AnnotationTarget? entityTarget
    )
    {
        var hasRules = false;
        var rules = new List<Annotation>();

        var danglingTarget = new AnnotationTarget(DeclarationKind.Member, string.Empty, entity)
        {
            IsInRecord = members.IsRecord,
        };

        while (true)
        {
            if (_tokens.StartsNewLine && _tokens.StartsStatement())
            {
                break;
            }

            if (_tokens.Current.Kind == TokenKind.Comma)
            {
                _tokens.Report(ItemEnd.Comma(_tokens.FilePath, _tokens.Current));
                _tokens.Advance();

                continue;
            }

            if (
                _tokens.IsAtCursor
                && _tokens.Current.Text != "@"
                && _tokens.Peek.Kind != TokenKind.Colon
            )
            {
                if (!hasRules && !members.IsRecord)
                {
                    _tokens.Asked?.Expects(new ExpectedWords(["rules"]));
                }

                _tokens.Advance();

                continue;
            }

            var first = _tokens.Current;
            var annotations = AnnotationReader.Read(_tokens);

            if (_tokens.Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                RefuseDangling(annotations, target: danglingTarget);

                break;
            }

            if (EntityRulePlacement.StartsRulesBlock(_tokens))
            {
                RefuseDangling(annotations, target: danglingTarget);

                EntityRulePlacement.ReadRulesBlock(_tokens, entity, hasRules, rules);
                hasRules = true;
            }
            else if (RemovedStatement.StartsAt(_tokens))
            {
                RefuseDangling(annotations, target: danglingTarget);

                ParseRemovedEntityStatement(members);
            }
            else if (_tokens.Current.Kind == TokenKind.Identifier)
            {
                var name = _tokens.Current;

                if (hasRules)
                {
                    _tokens.Report(
                        DiagnosticDescriptors.MemberAfterRulesBlock,
                        _tokens.LocationOf(name),
                        name.Text,
                        entity
                    );
                }

                ParseMember(entity, annotations, members);
                _tokens.Covered(name, first);
            }
            else
            {
                _tokens.Error(
                    $"unexpected '{TokenStream.Describe(_tokens.Current)}' in entity body"
                );

                _tokens.SkipLine();
            }
        }

        if (rules.Count == 0)
        {
            return;
        }

        MemberNamesInAnnotations.Say(_tokens.Said, rules, entity, isOfEntity: true);

        var ruleTarget = (entityTarget ?? new AnnotationTarget(DeclarationKind.Entity, entity)) with
        {
            IsRuleBlock = true,
            IsInRecord = members.IsRecord,
        };

        var declared = DeclarationAnnotations.Read(_tokens, rules, ruleTarget);
        members.Constraints.AddRange(declared.Constraints);
        members.Policies.AddRange(declared.Policies);
        members.Indexes.AddRange(declared.Indexes);

        if (entityTarget is not null)
        {
            EntityRulePlacement.RefuseSingleOwnMemberRules(
                _tokens,
                entity,
                rules,
                members.Properties,
                members.References
            );
        }
    }

    private void ParseRemovedEntityStatement(EntityMembers members)
    {
        var keyword = _tokens.Current.Text;

        if (RemovedStatement.Read(_tokens) is not { } removed)
        {
            return;
        }

        // What an entity would ignore is left out: the error of the old form already says so.
        if (removed.IsAboutTheEntity)
        {
            members.Constraints.Add(removed.Constraint!);
        }

        members.Reports.Add(takes =>
            ReportRemoved(
                removed.Location,
                keyword,
                ReplacementText.OfStatement(members.Declaration, keyword, removed.HeldTo(takes))
            )
        );
    }

    private void ReportWhatWaitsForTheEntities(IReadOnlyList<EntityModel> entities)
    {
        foreach (var waiting in _waiting)
        {
            waiting.Report(x => _takesOverEntity(x, waiting.Entity, entities));
        }
    }

    // The size of a scalar is written after its base, or is that of the alias that the base is (079).
    private TypeSize? ReadScalarSize(string name, AliasMeaning meaning, string baseType)
    {
        var ofAlias = (meaning as AliasMeaning.OfType)?.Size;

        if (!TypeSizeSyntax.StartsAt(_tokens))
        {
            return ofAlias;
        }

        if (meaning is AliasMeaning.OfType)
        {
            TypeSizeSyntax.Refuse(
                _tokens,
                $"Scalar '{name}'",
                "the size of an alias is written where it is declared"
            );

            return ofAlias;
        }

        return TypeSizeSyntax.Read(_tokens, baseType, $"Scalar '{name}'");
    }

    // scalar := 'scalar' Name 'extending' Base annotation* ';'
    private void ParseScalar(IReadOnlyList<Annotation> annotations)
    {
        var brokenBefore = _brokenTypes.Count;

        var read = ScalarSyntax.Read(
            _tokens,
            atExtending: () => ExpectAtCursor("extending"),
            atBase: () => TakeTypeAtCursor(TypePlace.ScalarBase),
            readSize: (nameToken, baseToken) =>
            {
                var meaning = _brokenTypes.ResolveRecording(_names, baseToken.Text);

                return ReadScalarSize(nameToken.Text, meaning, BaseTypeOf(meaning, baseToken.Text));
            }
        );

        if (read is null)
        {
            return;
        }

        var nameToken = read.Name;
        var name = nameToken.Text;
        var baseToken = read.Base;
        var written = baseToken.Text;
        var baseType = BaseTypeOf(_names.Resolve(written), written);

        foreach (var annotation in read.BeforeBase)
        {
            _tokens.Report(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                annotation.Location,
                $"'@{annotation.Name}' goes after the base type: 'scalar {name} extending {written} {annotation.Text}'"
            );
        }

        var declared = new LineAnnotations(annotations, [.. read.BeforeBase, .. read.After]);
        var target = new AnnotationTarget(DeclarationKind.Scalar, name) { ValueType = baseType };

        var onScalar = DeclarationAnnotations.Read(_tokens, declared.All, target);
        var constraints = onScalar.Constraints.ToList();

        if (read.RemovedBlock is { } block && read.BlockLocation is { } location)
        {
            constraints.AddRange(block.OfTheMember().Constraints());

            var held = HeldTo(block, name, baseType);

            // What is said of an annotation before the base is that it goes after it, as the new text has it.
            _tokens.Suggestions.Add(
                new RemovedFormSuggestion(
                    location,
                    DeclarationSpan(nameToken, declared.All),
                    [
                        .. ReplacementText.LeftOutOfScalar(held),
                        .. read.BeforeBase.Select(x => x.Location.TextSpan),
                    ]
                )
            );

            ReportRemoved(
                location,
                "{ … }",
                ReplacementText.OfScalar(name, written, declared.All, held)
            );
        }
        else
        {
            declared.ReportOldPlace(
                _tokens,
                "'scalar'",
                x => $"scalar {name} extending {written}{x}"
            );
        }

        _tokens.Covered(nameToken, _declarationStart);

        // The base must be a known value type (ORM033 otherwise).
        if (!TypeMap.TryMap(baseType, out _))
        {
            _tokens.Report(
                DiagnosticDescriptors.UnknownScalarBase,
                _tokens.LocationOf(baseToken),
                name,
                written
            );

            return;
        }

        if (_brokenTypes.Count > brokenBefore)
        {
            _brokenTypes.DeclareBrokenScalar(name);
        }

        var scalar = new ScalarTypeModel(
            name,
            baseType,
            new EquatableArray<ConstraintModel>([.. constraints]),
            _tokens.LocationOf(nameToken)
        )
        {
            ColumnType = ColumnTypes.Held(
                _tokens,
                onScalar.ColumnType,
                baseType,
                read.Size,
                $"Scalar '{name}'"
            ),
            Size = read.Size,
            CSharp = onScalar.CSharp is { } csharp
                ? new CSharpType(name, csharp.Type, csharp.Converter, baseType)
                : null,
        };

        _scalars[name] = scalar;

        TypeSizeRules.Report(_tokens, scalar);
        TypeSizeRules.ReportOneLength(_tokens, baseType, constraints);
        _declaredScalars.Add(scalar);
    }

    // member := name ':' typeExpr annotation* ';'
    // typeExpr := ('Set'|'List'|'Bag') '<' Target '>' | 'Map' '<' Key ',' Target '>' | Type ['?']
    private void ParseMember(
        string entity,
        IReadOnlyList<Annotation> annotations,
        EntityMembers members
    )
    {
        if (_members.ReadName() is not { } nameToken)
        {
            _tokens.SkipStatement();

            return;
        }

        _tokens.Said?.Declare(nameToken, NameKind.Member);

        TakeTypeAtCursor(
            TypePlace.Member,
            _tokens.IsAtCursor
                ? new WrittenMember(entity, nameToken.Text)
                {
                    NamesItsKey = IsFollowedByBy(),
                    IsKey = IsFollowedByPrimary(),
                }
                : null
        );

        if (_members.StartsCollection(out _))
        {
            if (_collections.Read(nameToken) is { } collection)
            {
                EndCollection(entity, collection, annotations, members);
            }

            return;
        }

        if (_tokens.Current.Kind == TokenKind.Identifier)
        {
            var written = _tokens.PeekTypeName();
            var meaning = _brokenTypes.ResolveRecording(_names, written.Text);

            // An alias of a collection is read, and said, by the reader of collections.
            if (meaning is not AliasMeaning.OfCollection)
            {
                _tokens.Said?.Type(written);
            }

            if (meaning is AliasMeaning.Broken)
            {
                _tokens.AdvanceTypeName();
                _tokens.SkipRestOfLine();

                return;
            }

            if (meaning is AliasMeaning.OfCollection alias)
            {
                var aliased = _collections.ReadAliased(nameToken, alias);
                EndCollection(entity, aliased, annotations, members);

                return;
            }
        }

        if (_members.ReadType(nameToken, entity) is not { } signature)
        {
            _tokens.SkipStatement();

            return;
        }

        _brokenTypes.RecordIfBrokenScalar(signature.ResolvedType);
        var name = nameToken.Text;

        if (_tokens.Current.Kind == TokenKind.LeftParen)
        {
            var location = _tokens.LocationOf(_tokens.Current);

            if (CollectionOptionsReader.Read(_tokens) is not null)
            {
                CollectionOptions.Refuse(_tokens, location, name);
            }
        }

        var type = _tokens.TextFrom(signature.Type);
        var declared = new LineAnnotations(annotations, AnnotationReader.ReadForMember(_tokens));
        MemberNamesInAnnotations.Say(_tokens.Said, declared.All, entity, isOfEntity: false);

        var block = EndMember(
            members,
            nameToken,
            name,
            type,
            declared,
            signature.IsReference ? null : signature.ValueType
        );

        // A key of several members, written in the block of one, is of the entity.
        members.Constraints.AddRange(new RemovedBlock(block.OfTheEntity()).Constraints());

        var target = new AnnotationTarget(DeclarationKind.Member, name, entity)
        {
            ValueType = signature.IsReference ? null : signature.ValueType,
            IsNullable = signature.IsNullable,
            IsInRecord = members.IsRecord,
        };

        switch (_members.Declare(signature, declared.All, block, target))
        {
            case ValueMember value:
                members.Properties.Add(value.Property);
                members.Indexes.AddRange(value.Indexes);
                break;
            case ReferenceMember reference:
                members.References.Add(reference.Reference);
                members.Constraints.AddRange(reference.Constraints);
                members.Indexes.AddRange(reference.Indexes);
                break;
        }
    }

    // The ';' of a member, or what stood there before annotations: a block, or the modifiers removed in 012.
    private RemovedBlock EndMember(
        EntityMembers members,
        Token nameToken,
        string name,
        string type,
        LineAnnotations annotations,
        string? valueType
    )
    {
        var location = _tokens.LocationOf(_tokens.Current);

        if (_tokens.Current.Kind == TokenKind.LeftBrace)
        {
            var block = ReadRemovedBlock();
            WaitToReport("{ … }", block);

            return block;
        }

        if (IsRemovedModifier())
        {
            var modifier = _tokens.Current.Text;
            var block = ReadRemovedModifiers();
            SkipPastEndOfModifiers();
            WaitToReport(modifier, block);

            return block;
        }

        EndEntityMember();
        annotations.ReportOldPlace(_tokens, "a member", x => $"{name}: {type}{x}");

        return new RemovedBlock([]);

        void WaitToReport(string removed, RemovedBlock block)
        {
            var held = HeldTo(block, name, valueType);
            var declaration = DeclarationSpan(nameToken, annotations.All);
            var isReference = valueType is null;

            members.Reports.Add(takes =>
            {
                var said = held.HeldTo(takes);

                _tokens.Suggestions.Add(
                    new RemovedFormSuggestion(
                        location,
                        declaration,
                        ReplacementText.LeftOutOfMember(said, isReference)
                    )
                );

                ReportRemoved(
                    location,
                    removed,
                    ReplacementText.OfMember(
                        members.Declaration,
                        $"{name}: {type}",
                        annotations.All,
                        said,
                        isReference
                    )
                );
            });
        }
    }

    // What the type of a member does not take is not to be suggested for it. A reference and an unknown type have no
    // type to judge by.
    private RemovedBlock HeldTo(RemovedBlock block, string member, string? valueType)
    {
        if (valueType is null || !TypeMap.TryMap(valueType, out var clrType))
        {
            return block;
        }

        var property = new PropertyModel(member, valueType, clrType, false, false, false, null);

        return block.HeldTo(property, _takes);
    }

    // Anything else after them is an error, not to be swallowed without a word.
    private void SkipPastEndOfModifiers() => EndEntityMember();

    private void EndEntityMember() =>
        _tokens.EndsItem(inBlock: true, startsNext: StartsEntityBodyItem);

    private bool StartsEntityBodyItem() =>
        EntityRulePlacement.StartsRulesBlock(_tokens)
        || RemovedStatement.StartsAt(_tokens)
        || (_tokens.Current.Kind == TokenKind.Identifier && _tokens.Peek.Kind == TokenKind.Colon)
        || AnnotationReader.StartsAnnotation(_tokens.Current);

    // The options, the annotations and the ';' of a collection, which `member` declares without them.
    private void EndCollection(
        string entity,
        CollectionMember member,
        IReadOnlyList<Annotation> annotations,
        EntityMembers members
    )
    {
        var (reference, first) = member;
        var name = reference.Name;

        // A table of its own comes first: 'value:' beside 'table:' names a column of it, and no member of an entity.
        if (_tables.IsOfTable(reference))
        {
            EndTableCollection(entity, member, annotations, members);

            return;
        }

        if (_values.IsOfValues(reference) && _values.IsReadFromEntity())
        {
            EndReadValues(entity, member, annotations, members);

            return;
        }

        if (_values.IsOfValues(reference))
        {
            EndValueCollection(entity, member, annotations, members);

            return;
        }

        // A collection of entities takes no '?' inside of its type.
        if (member.IsOptional)
        {
            _tokens.Report(
                DiagnosticDescriptors.SyntaxError,
                reference.TargetLocation,
                "'?' is not part of the type of a collection of entities"
            );
        }

        var options = _collections.ReadOptions(member);

        if (_tokens.IsKeyword("by"))
        {
            new ReferenceKeyClauseReader(_tokens).RefuseByOnNonReference(
                name,
                reference.TargetEntity,
                "'by (…)' is only valid on a to-one reference, not a collection"
            );
        }

        var type = _tokens.TextFrom(first);
        List<Annotation> all = [.. annotations, .. AnnotationReader.ReadForMember(_tokens)];
        MemberNamesInAnnotations.Say(_tokens.Said, all, entity, isOfEntity: false);
        var removed = all.Where(x => RemovedAnnotationNames.Is(x)).ToList();

        DeclarationAnnotations.Read(
            _tokens,
            [.. all.Except(removed)],
            new AnnotationTarget(DeclarationKind.Collection, name, entity)
        );

        var declared = _collections.Declare(member, options, removed);

        var declaration = _tokens.SpanFrom(
            all.Select(x => x.Location.TextSpan.Start)
                .Append(reference.NameLocation!.TextSpan.Start)
                .Min()
        );

        _tokens.Suggestions.AddRange(
            removed.Select(x => new RemovedFormSuggestion(x.Location, declaration, []))
        );

        if (_tokens.Current.Kind == TokenKind.LeftBrace)
        {
            var location = _tokens.LocationOf(_tokens.Current);
            ReadRemovedBlock();

            // The new text has none of the annotations.
            _tokens.Suggestions.Add(
                new RemovedFormSuggestion(
                    location,
                    declaration,
                    [.. all.Select(x => x.Location.TextSpan)]
                )
            );

            ReportRemoved(location, "{ … }", ReplacementText.OfCollection(name, type));
        }
        else
        {
            EndEntityMember();
        }

        members.References.Add(declared);
    }

    // What ends a collection of values, which is the column of a property (037).
    private void EndValueCollection(
        string entity,
        CollectionMember member,
        IReadOnlyList<Annotation> annotations,
        EntityMembers members
    )
    {
        var declared = _values.Declare(member, annotations, entity, members.IsRecord);
        EndEntityMember();

        if (declared is null)
        {
            _brokenTypes.RecordRefusedCollection();

            return;
        }

        members.Properties.Add(declared.Property);
        members.Indexes.AddRange(declared.Indexes);
    }

    private void EndReadValues(
        string entity,
        CollectionMember member,
        IReadOnlyList<Annotation> annotations,
        EntityMembers members
    )
    {
        var reference = _values.DeclareRead(member, annotations, entity);
        EndEntityMember();

        if (reference is null)
        {
            _brokenTypes.RecordRefusedCollection();

            return;
        }

        members.References.Add(reference);
    }

    // What ends a collection with a table of its own, which is no column and no member of the type (048).
    private void EndTableCollection(
        string entity,
        CollectionMember member,
        IReadOnlyList<Annotation> annotations,
        EntityMembers members
    )
    {
        var collection = _tables.Declare(member, annotations, entity);
        EndEntityMember();

        if (collection is null)
        {
            _brokenTypes.RecordRefusedCollection();

            return;
        }

        members.Collections.Add(collection);
    }

    private RemovedBlock ReadRemovedBlock() => RemovedBlock.Read(_tokens);

    // `primary`, `concurrency` or `db("…")` after the type of a member (removed in 012).
    private bool IsRemovedModifier() =>
        !_tokens.StartsNewLine
        && _tokens.Peek.Kind != TokenKind.Colon
        && (
            _tokens.IsKeyword("primary")
            || _tokens.IsKeyword("concurrency")
            || _tokens.IsKeyword("db")
        );

    private RemovedBlock ReadRemovedModifiers()
    {
        var statements = new List<RemovedStatement>();

        while (IsRemovedModifier())
        {
            var location = _tokens.LocationOf(_tokens.Current);

            // Without a name, with parentheses or not, it said nothing.
            if (_tokens.IsKeyword("db"))
            {
                var column = ReadRemovedColumn();

                statements.Add(
                    new RemovedStatement(
                        AnnotationCatalog.Column,
                        null,
                        column,
                        column is null ? string.Empty : $"@column(\"{column}\")",
                        location
                    )
                );

                continue;
            }

            var modifier = _tokens.Advance().Text;
            var kind = AnnotationCatalog.Find(modifier)?.Constraint;

            statements.Add(
                new RemovedStatement(
                    modifier,
                    kind is { } constraint
                        ? new ConstraintModel(constraint, default, default, default, null, location)
                        : null,
                    null,
                    $"@{modifier}",
                    location
                )
            );
        }

        return new RemovedBlock(statements);
    }

    private string? ReadRemovedColumn()
    {
        if (RemovedDatabaseName.Read(_tokens, most: 1) is { } database)
        {
            return database.Names.Count > 0 ? database.Names[0] : null;
        }

        _tokens.Advance();

        return null;
    }

    private void ReportRemoved(LocationInfo location, string removed, string newText) =>
        _tokens.Report(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            location,
            $"'{removed}'",
            newText
        );

    private void RefuseDangling(
        IReadOnlyList<Annotation> annotations,
        AnnotationTarget? target = null,
        bool allowsArguments = true
    )
    {
        if (_tokens.Asked is not null)
        {
            AnnotationArgumentExpectations.ExpectAt(_tokens, annotations, target, allowsArguments);
        }

        if (_isLost)
        {
            return;
        }

        foreach (var annotation in annotations)
        {
            if (
                target?.Kind != DeclarationKind.Function
                || !FunctionAnnotations.IsOfAFunction(annotation)
            )
            {
                _tokens.Report(AnnotationPlacement.Dangling(annotation));
            }
        }
    }

    /// <param name="filePath">The path of the file.</param>
    /// <param name="text">Its text.</param>
    /// <param name="names">The names of its module, from every file of it.</param>
    /// <param name="takes">Whether a value takes a constraint.</param>
    /// <param name="takesOverEntity">Whether an entity takes a constraint over its members.</param>
    /// <param name="said">What is told of the names that are read, if anything is.</param>
    /// <param name="cursor">Where a completion is asked for, if one is.</param>
    /// <param name="imports">What the file takes from the other files.</param>
    public static ParseResult Parse(
        string filePath,
        string text,
        ModuleNames names,
        ConstraintAcceptance takes,
        EntityConstraintAcceptance takesOverEntity,
        ParserNames? said = null,
        AskedCursor? cursor = null,
        FileImports? imports = null
    ) =>
        new SchemaParser(
            filePath,
            text,
            names,
            takes,
            takesOverEntity,
            said,
            cursor,
            imports ?? FileImports.None
        ).ParseSchema();

    // From the first of the annotations, which may stand in front, to what was read last.
    private TextSpan DeclarationSpan(Token name, IReadOnlyList<Annotation> annotations) =>
        _tokens.SpanFrom(
            annotations.Select(x => x.Location.TextSpan.Start).Append(name.Start).Min()
        );

    // A broken alias leaves the scalar a value, so that what has it says nothing more.
    private static string BaseTypeOf(AliasMeaning meaning, string written) =>
        meaning switch
        {
            AliasMeaning.OfType alias => alias.Type,
            AliasMeaning.Broken => "String",
            _ => written,
        };

    private static void AddEntity(EntityModel? entity, List<EntityModel> entities)
    {
        if (entity is not null)
        {
            entities.Add(entity);
        }
    }

    // The report of an old form in an entity, given whether the entity takes a statement about its members.
    private sealed record WaitingReport(
        EntityModel Entity,
        System.Action<System.Func<ConstraintModel, bool>> Report
    );
}
