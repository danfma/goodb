using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Types;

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
);

/// <summary>
/// Hand-written recursive-descent parser for the GoodbQL schema grammar (FR-047): a module declaration, scalars and
/// entities whose members use a unified <c>name: [multi] Type[?];</c> form, each with its annotations in front (028).
/// A member typed as a known value type is a property; otherwise it is a link. Members are required by default; a
/// trailing <c>?</c> makes them optional. The forms that annotations replaced are read too, so that each is one error
/// showing its new text.
/// </summary>
internal sealed class SchemaParser
{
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

    // Feature 012 US5: entities parsed so far (for `extending` base lookup; bases must precede use,
    // which also makes inheritance cycles impossible — a forward/self reference is simply not found).
    private readonly Dictionary<string, EntityModel> _entitiesByName = new(
        System.StringComparer.Ordinal
    );

    private readonly List<WaitingReport> _waiting = [];

    private readonly ModuleNames _names;

    // Scalars whose base is a broken alias: what has one is as short of its type as what names the alias.
    private readonly HashSet<string> _brokenScalars = new(System.StringComparer.Ordinal);

    // The traits of this file that are refused (ORM323), and whether something extends one.
    private readonly HashSet<string> _refusedTraits = new(System.StringComparer.Ordinal);
    private string? _moduleSchema;
    private int _brokenAliasUses;
    private bool _extendsRefusedTrait;

    // Past a token that starts no declaration, an annotation says nothing more about what is wrong.
    private bool _isLost;

    private SchemaParser(
        string filePath,
        string text,
        ModuleNames names,
        ConstraintAcceptance takes,
        EntityConstraintAcceptance takesOverEntity
    )
    {
        _tokens = new TokenStream(filePath, text, _diagnostics);
        _names = names;
        _members = new MemberParser(_tokens, _scalars, names);
        _takes = takes;
        _takesOverEntity = takesOverEntity;
    }

    /// <param name="filePath">The path of the file.</param>
    /// <param name="text">Its text.</param>
    /// <param name="names">The names of its module, from every file of it.</param>
    /// <param name="takes">Whether a value takes a constraint.</param>
    /// <param name="takesOverEntity">Whether an entity takes a constraint over its members.</param>
    public static ParseResult Parse(
        string filePath,
        string text,
        ModuleNames names,
        ConstraintAcceptance takes,
        EntityConstraintAcceptance takesOverEntity
    ) => new SchemaParser(filePath, text, names, takes, takesOverEntity).ParseSchema();

    private ParseResult ParseSchema()
    {
        var moduleName = ModuleNames.UnnamedModule;
        var entities = new List<EntityModel>();
        var annotations = AnnotationReader.Read(_tokens);

        if (_tokens.IsKeyword("module"))
        {
            moduleName = ParseModule(annotations);
            annotations = AnnotationReader.Read(_tokens);
        }

        while (!_tokens.IsAtEnd)
        {
            ParseDeclaration(annotations, entities);
            annotations = AnnotationReader.Read(_tokens);
        }

        RefuseDangling(annotations);
        ReportWhatWaitsForTheEntities(entities);

        return new ParseResult(
            moduleName,
            entities,
            _diagnostics,
            _moduleSchema,
            _brokenAliasUses > 0 || _extendsRefusedTrait
        );
    }

    // module := annotation* 'module' name ';'
    // What is wrong with the declaration itself is the UnitParser's to say: it reads the same text.
    private string ParseModule(IReadOnlyList<Annotation> annotations)
    {
        _tokens.Advance(); // 'module'
        var name = ModuleNames.UnnamedModule;

        if (_tokens.Current.Kind == TokenKind.Identifier)
        {
            name = _tokens.Advance().Text;
        }

        var target = new AnnotationTarget(DeclarationKind.Module, name);
        _moduleSchema = DeclarationAnnotations.Read(_tokens, annotations, target).Schema;

        if (RemovedDatabaseName.Read(_tokens, most: 1) is { } removed)
        {
            _moduleSchema = removed.Names.Count > 0 ? removed.Names[0] : null;

            ReportRemoved(
                removed.Location,
                "db(…)",
                _moduleSchema is null
                    ? $"'module {name};'"
                    : $"'@schema(\"{_moduleSchema}\") module {name};'"
            );
        }

        _tokens.Accept(TokenKind.Semicolon);

        return name;
    }

    private void ParseDeclaration(List<Annotation> annotations, List<EntityModel> entities)
    {
        if (_tokens.IsKeyword("entity"))
        {
            AddEntity(ParseEntity(annotations, EntityKind.Concrete), entities);
        }
        else if (_tokens.IsKeyword("abstract"))
        {
            _tokens.Advance();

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
        else if (_tokens.IsKeyword("trait"))
        {
            AddEntity(ParseEntity(annotations, EntityKind.Trait), entities);
        }
        else if (_tokens.IsKeyword("scalar"))
        {
            ParseScalar(annotations);
        }
        else if (_tokens.IsKeyword("alias"))
        {
            ParseAlias(annotations);
        }
        else if (
            _tokens.IsKeyword("query")
            || _tokens.IsKeyword("mutation")
            || _tokens.IsKeyword("command")
            || _tokens.IsKeyword("group")
        )
        {
            // Nothing is declared by the removed 'command', which the UnitParser refuses.
            if (_tokens.IsKeyword("command"))
            {
                RefuseDangling(annotations);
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

    // What an alias stands for is read before any file is (035); here only its syntax and annotations are judged.
    private void ParseAlias(IReadOnlyList<Annotation> annotations)
    {
        var alias = AliasSyntax.Read(_tokens);
        var target = new AnnotationTarget(DeclarationKind.Alias, alias?.Name.Text ?? "…");
        DeclarationAnnotations.Read(_tokens, annotations, target);
    }

    // The alias that a type is written with, if it is one.
    private ModuleAlias? AliasOf(string written)
    {
        var alias = _names.Find(written);
        _brokenAliasUses += alias is { Type: null } ? 1 : 0;

        return alias;
    }

    private void CountBrokenScalar(string type) =>
        _brokenAliasUses += _brokenScalars.Contains(type) ? 1 : 0;

    // entity := annotation* (['abstract'] 'entity' | 'trait') name ['extending' name, …] '{' (annotation* member)* '}'
    private EntityModel? ParseEntity(IReadOnlyList<Annotation> annotations, EntityKind kind)
    {
        var word = _tokens.Advance().Text; // 'entity' or 'trait'

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            var article = kind == EntityKind.Trait ? "a" : "an";
            _tokens.Error($"expected {article} {word} name after '{word}'");

            return null;
        }

        var nameToken = _tokens.Advance();
        var name = nameToken.Text;
        var brokenBefore = _brokenAliasUses;
        var extends = ParseExtends();

        var declared = DeclarationAnnotations.Read(
            _tokens,
            annotations,
            new AnnotationTarget(kind.Declaration(), name)
        );

        // A trait is as new as annotations, so it never had a 'db(…)'.
        var (table, schema) =
            kind == EntityKind.Trait
                ? default
                : ParseRemovedTable(name, kind == EntityKind.Abstract);

        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' to open the entity body"))
        {
            return null;
        }

        var members = new EntityMembers { Declaration = $"{word} {name}" };
        members.Constraints.AddRange(declared.Constraints);
        ParseEntityBody(name, members);
        _tokens.Expect(TokenKind.RightBrace, "'}' to close the entity body");

        if (kind.CountsOnce())
        {
            members.DeclaredByTrait(name);
        }

        var flattened = Flatten(name, kind, nameToken, extends, members);
        var extendsRefused = extends.Any(_refusedTraits.Contains);
        _extendsRefusedTrait |= extendsRefused;

        var model = new EntityModel(
            name,
            new EquatableArray<PropertyModel>([.. flattened.Properties]),
            new EquatableArray<ReferenceModel>([.. flattened.References]),
            declared.Table ?? table,
            Kind: kind,
            Extends: new EquatableArray<string>([.. extends]),
            Constraints: new EquatableArray<ConstraintModel>([.. flattened.Constraints]),
            SchemaOverride: declared.Schema ?? schema,
            NameLocation: _tokens.LocationOf(nameToken)
        )
        {
            LacksMembers =
                _brokenAliasUses > brokenBefore
                || extendsRefused
                || extends.Any(x =>
                    _entitiesByName.TryGetValue(x, out var extended) && extended.LacksMembers
                ),
        };

        // A trait with a name that something else has is refused for it (ORM323), and takes nothing over.
        if (
            kind == EntityKind.Trait
            && (_entitiesByName.ContainsKey(name) || _names.RefusedTraits.Contains(name))
        )
        {
            _refusedTraits.Add(name);
            Await(model, members);

            return null;
        }

        _entitiesByName[name] = model;
        Await(model, members);

        return model;
    }

    // The old forms of a refused trait are told as those of any other declaration.
    private void Await(EntityModel entity, EntityMembers members) =>
        _waiting.AddRange(members.Reports.Select(x => new WaitingReport(entity, x)));

    // Optional inheritance: `entity Y extending A, B { … }` (US5). Bases must be declared earlier.
    private List<string> ParseExtends()
    {
        var extends = new List<string>();

        if (!_tokens.IsKeyword("extending"))
        {
            return extends;
        }

        _tokens.Advance();

        do
        {
            if (_tokens.Current.Kind != TokenKind.Identifier)
            {
                _tokens.Error("expected a base entity name after 'extending'");

                break;
            }

            var written = _tokens.Advance().Text;

            // A broken alias is no base at all; one of a collection is as unknown as its name.
            switch (AliasOf(written))
            {
                case null:
                case { Type.IsCollection: true }:
                    extends.Add(written);
                    break;
                case { Type: { } type }:
                    extends.Add(type.Name);
                    break;
            }
        } while (_tokens.Accept(TokenKind.Comma));

        return extends;
    }

    // The `db("table")` or `db("schema", "table")` that '@table' replaced.
    private (string? Table, string? Schema) ParseRemovedTable(string entity, bool isAbstract)
    {
        if (RemovedDatabaseName.Read(_tokens, most: 2) is not { } removed)
        {
            return (null, null);
        }

        var table = removed.Names.Count > 0 ? removed.Names[removed.Names.Count - 1] : null;
        var schema = removed.Names.Count > 1 ? removed.Names[0] : null;

        var newText = (table, schema) switch
        {
            // It has no table of its own, so the name there said nothing and '@table' would be refused.
            _ when isAbstract => $"'abstract entity {entity}'",
            (null, _) => $"'entity {entity}'",
            (_, null) => $"'@table(\"{table}\")' before 'entity {entity}'",
            _ => $"'@table(\"{table}\", schema: \"{schema}\")' before 'entity {entity}'",
        };

        ReportRemoved(removed.Location, "db(…)", newText);

        return (table, schema);
    }

    private void ParseEntityBody(string entity, EntityMembers members)
    {
        while (true)
        {
            var annotations = AnnotationReader.Read(_tokens);

            if (_tokens.Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                RefuseDangling(annotations);

                return;
            }

            if (RemovedStatement.StartsAt(_tokens))
            {
                RefuseDangling(annotations);
                ParseRemovedEntityStatement(members);
            }
            else if (_tokens.Current.Kind == TokenKind.Identifier)
            {
                ParseMember(entity, annotations, members);
            }
            else
            {
                _tokens.Error(
                    $"unexpected '{TokenStream.Describe(_tokens.Current)}' in entity body"
                );

                _tokens.SkipStatement();
            }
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
                NewPlaceOf(members.Declaration, keyword, removed.HeldTo(takes))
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

    // Where the annotation that replaces a statement of an entity is written.
    private static string NewPlaceOf(string declaration, string keyword, RemovedStatement removed)
    {
        if (removed.HasNoAnnotation)
        {
            return $"nothing, as no annotation says '{removed.Name}'";
        }

        if (keyword == "annotation")
        {
            return "nothing, as it had no effect on an entity";
        }

        if (removed.Refusal is not null)
        {
            return $"nothing, {removed.Refusal}";
        }

        if (
            removed.Constraint is
            { Kind: ConstraintKind.Primary or ConstraintKind.Unique, Targets.Count: 0 }
        )
        {
            return $"nothing, as '{removed.Name}' without 'on (…)' had no effect on an entity";
        }

        var isOfOneMember =
            removed.Constraint?.Kind
            is not (
                null
                or ConstraintKind.Primary
                or ConstraintKind.Unique
                or ConstraintKind.Check
            );

        return isOfOneMember
            ? $"'{removed.NewText}' before the member"
            : $"'{removed.NewText}' before '{declaration}'";
    }

    // Inheritance (US5): inherited members + constraints from each base are composed into this entity's single
    // table. Bases are looked up among already-parsed entities (so a cycle or forward reference simply isn't
    // found). A duplicate member name → ORM034. What a trait declares is taken once, however it is reached (035).
    private EntityMembers Flatten(
        string entity,
        EntityKind kind,
        Token nameToken,
        IReadOnlyList<string> extends,
        EntityMembers own
    )
    {
        var flattened = new EntityMembers();
        var claimed = new Dictionary<string, string?>(System.StringComparer.Ordinal);

        void Add(EntityMembers from, bool isInherited)
        {
            foreach (var property in from.Properties)
            {
                if (Claim(property.Name, property.Trait, isInherited))
                {
                    flattened.Properties.Add(property);
                }
            }

            foreach (var reference in from.References)
            {
                if (Claim(reference.Name, reference.Trait, isInherited))
                {
                    flattened.References.Add(reference);
                }
            }

            flattened.Constraints.AddRange(
                from.Constraints.Where(x => x.Trait is null || !flattened.Constraints.Contains(x))
            );
        }

        bool Claim(string member, string? trait, bool isInherited)
        {
            if (!claimed.TryGetValue(member, out var holder))
            {
                claimed.Add(member, trait);

                return true;
            }

            if (!isInherited || trait is null || holder != trait)
            {
                ReportInheritanceConflict(entity, $"duplicate member '{member}'", nameToken);
            }

            return false;
        }

        foreach (var baseName in extends)
        {
            // What holds the name of a refused trait is not what was meant to be extended.
            if (_refusedTraits.Contains(baseName) && _names.RefusedTraits.Contains(baseName))
            {
                continue;
            }

            if (!_entitiesByName.TryGetValue(baseName, out var baseEntity))
            {
                ReportInheritanceConflict(
                    entity,
                    $"unknown or not-yet-declared base '{baseName}'",
                    nameToken
                );

                continue;
            }

            if (!kind.MayExtend(baseEntity.Kind))
            {
                ReportInheritanceConflict(
                    entity,
                    $"a trait extends traits alone, and '{baseName}' is an {baseEntity.Kind.Noun()}",
                    nameToken
                );

                continue;
            }

            Add(EntityMembers.Of(baseEntity), isInherited: true);
        }

        Add(own, isInherited: false);

        return flattened;
    }

    private void ReportInheritanceConflict(string entity, string detail, Token at) =>
        _tokens.Report(
            DiagnosticDescriptors.InheritanceConflict,
            _tokens.LocationOf(at),
            entity,
            detail
        );

    // scalar := annotation* 'scalar' Name 'extending' Base ';'
    private void ParseScalar(IReadOnlyList<Annotation> annotations)
    {
        _tokens.Advance(); // 'scalar'

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error("expected a scalar type name after 'scalar'");

            return;
        }

        var nameToken = _tokens.Advance();
        var name = nameToken.Text;

        if (!_tokens.IsKeyword("extending"))
        {
            _tokens.Error("expected 'extending' after the scalar name");

            return;
        }

        _tokens.Advance();

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error("expected a base type after 'extending'");

            return;
        }

        var baseToken = _tokens.Advance();
        var written = baseToken.Text;
        var brokenBefore = _brokenAliasUses;

        // A broken alias leaves the scalar a value, so that what has it says nothing more.
        var baseType = AliasOf(written) switch
        {
            null or { Type.IsCollection: true } => written,
            { Type: { } type } => type.Name,
            _ => "String",
        };

        var target = new AnnotationTarget(DeclarationKind.Scalar, name);

        var constraints = DeclarationAnnotations
            .Read(_tokens, annotations, target)
            .Constraints.ToList();

        if (_tokens.Current.Kind == TokenKind.LeftBrace)
        {
            var location = _tokens.LocationOf(_tokens.Current);
            var block = ReadRemovedBlock();
            constraints.AddRange(block.OfTheMember().Constraints());

            var held = HeldTo(block, name, baseType);
            ReportRemoved(location, "{ … }", NewScalarText(name, written, annotations, held));
        }
        else
        {
            _tokens.Expect(TokenKind.Semicolon, "';' after the scalar");
        }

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

        if (_brokenAliasUses > brokenBefore)
        {
            _brokenScalars.Add(name);
        }

        _scalars[name] = new ScalarTypeModel(
            name,
            baseType,
            new EquatableArray<ConstraintModel>([.. constraints]),
            _tokens.LocationOf(nameToken)
        );
    }

    // member := annotation* name ':' typeExpr ';'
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

        if (_members.StartsCollection(out _))
        {
            ParseCollectionReference(entity, nameToken, annotations, members);

            return;
        }

        if (
            _tokens.Current.Kind == TokenKind.Identifier
            && AliasOf(_tokens.Current.Text) is { } alias
        )
        {
            if (alias.Type is null)
            {
                _tokens.SkipStatement();

                return;
            }

            if (alias.Type.IsCollection)
            {
                ParseAliasedCollection(entity, nameToken, alias, annotations, members);

                return;
            }
        }

        if (_members.ReadType(nameToken) is not { } signature)
        {
            _tokens.SkipStatement();

            return;
        }

        CountBrokenScalar(signature.ResolvedType);
        var name = nameToken.Text;

        if (_tokens.Current.Kind == TokenKind.LeftParen)
        {
            var location = _tokens.LocationOf(_tokens.Current);

            if (CollectionOptionsReader.Read(_tokens) is not null)
            {
                CollectionOptions.Refuse(_tokens, location, name);
            }
        }

        var block = EndMember(
            members,
            name,
            _tokens.TextFrom(signature.Type),
            annotations,
            signature.IsReference ? null : signature.ValueType
        );

        // A key of several members, written in the block of one, is of the entity.
        members.Constraints.AddRange(new RemovedBlock(block.OfTheEntity()).Constraints());

        var target = new AnnotationTarget(DeclarationKind.Member, name, entity);

        switch (_members.Declare(signature, annotations, block, target))
        {
            case ValueMember value:
                members.Properties.Add(value.Property);
                break;
            case ReferenceMember reference:
                members.References.Add(reference.Reference);
                break;
        }
    }

    // The ';' of a member, or what stood there before annotations: a block, or the modifiers removed in 012.
    private RemovedBlock EndMember(
        EntityMembers members,
        string name,
        string type,
        IReadOnlyList<Annotation> annotations,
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

        _tokens.Expect(TokenKind.Semicolon, "';' after the member");

        return new RemovedBlock([]);

        void WaitToReport(string removed, RemovedBlock block)
        {
            var held = HeldTo(block, name, valueType);

            members.Reports.Add(takes =>
                ReportRemoved(
                    location,
                    removed,
                    NewMemberText(
                        members.Declaration,
                        $"{name}: {type};",
                        annotations,
                        held.HeldTo(takes),
                        isReference: valueType is null
                    )
                )
            );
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
    private void SkipPastEndOfModifiers()
    {
        if (
            _tokens.Current.Kind != TokenKind.RightBrace
            && !_tokens.Expect(TokenKind.Semicolon, "';' after the member")
        )
        {
            _tokens.SkipStatement();
        }
    }

    // A scalar has no column and no members, so what named either is left out of the text to write.
    private static string NewScalarText(
        string name,
        string baseType,
        IReadOnlyList<Annotation> annotations,
        RemovedBlock block
    )
    {
        var refused = block
            .Statements.Where(x => x.Column is { Length: > 0 })
            .Concat(block.OfTheEntity())
            // What no annotation is written for is told with its own reason.
            .Where(x => x.Refusal is null)
            .ToList();

        var staying = new RemovedBlock([.. block.Statements.Except(refused)]);
        var text = $"'{Joined(annotations, staying)}scalar {name} extending {baseType};'";

        return WithoutTheUnsaid(Without(text, refused, "a scalar"), block);
    }

    private static string Without(
        string text,
        List<RemovedStatement> refused,
        string declaration
    ) =>
        refused.Count == 0
            ? text
            : $"{text}, without '{string.Join(" ", refused.Select(x => x.NewText))}', which {declaration} does not take";

    // What no annotation says is not suggested, and is named so that nobody looks for it in the text to write.
    private static string WithoutTheUnsaid(string text, RemovedBlock block)
    {
        var unsaid = block.Statements.Where(x => x.HasNoAnnotation).Select(x => x.Name).ToList();

        var said =
            unsaid.Count == 0
                ? text
                : $"{text}, without '{string.Join(" ", unsaid)}', which no annotation says";

        return said
            + string.Concat(
                block
                    .Statements.Where(x => x.Refusal is not null)
                    .Select(x => $", without '{x.Name}', {x.Refusal}")
            );
    }

    // The new text of a member that had a block: what stays with it, what moves to the entity, and what a
    // reference cannot take.
    private static string NewMemberText(
        string declaration,
        string member,
        IReadOnlyList<Annotation> annotations,
        RemovedBlock block,
        bool isReference
    )
    {
        var staying = block.OfTheMember().Statements;
        var refused = staying
            .Where(x => isReference && x.Constraint is not null && x.Refusal is null)
            .ToList();

        var annotated =
            $"'{Joined(annotations, new RemovedBlock([.. staying.Except(refused)]))}{member}'";

        var moved = string.Join(
            " ",
            block.OfTheEntity().Select(x => x.NewText).Where(x => x.Length > 0)
        );

        var text =
            moved.Length == 0 ? annotated : $"{annotated} and '{moved}' before '{declaration}'";

        return WithoutTheUnsaid(Without(text, refused, "a reference"), block);
    }

    private void ParseCollectionReference(
        string entity,
        Token nameToken,
        IReadOnlyList<Annotation> annotations,
        EntityMembers members
    )
    {
        if (CollectionSyntax.Read(_tokens) is not { } collection)
        {
            return;
        }

        var keyType = collection.Key is { } key ? TypeInside(key) : null;

        if (collection.Key is not null && keyType is null)
        {
            _tokens.SkipStatement();

            return;
        }

        if (TypeInside(collection.Element) is not { } element)
        {
            _tokens.SkipStatement();

            return;
        }

        var reference = CollectionOf(
            nameToken,
            collection.Element,
            collection.ToTypeReference() with
            {
                Name = element,
                KeyType = keyType,
            },
            _names.Find(collection.Element.Text)?.Name
        );

        EndCollection(entity, collection.First, reference, annotations, members);
    }

    // A member whose type is an alias of a collection (035).
    private void ParseAliasedCollection(
        string entity,
        Token nameToken,
        ModuleAlias alias,
        IReadOnlyList<Annotation> annotations,
        EntityMembers members
    )
    {
        var written = _tokens.Advance();
        var reference = CollectionOf(nameToken, written, alias.Type!, alias.Name);

        EndCollection(entity, written, reference, annotations, members);
    }

    // The one place where a collection member is made of its type, so that what a type says is carried once.
    private ReferenceModel CollectionOf(
        Token nameToken,
        Token target,
        TypeReference type,
        string? alias
    )
    {
        if (type.KeyType is { } declaredKey)
        {
            CountBrokenScalar(declaredKey);
        }

        // A custom scalar counts as its base, as the type of a member does.
        var keyType =
            type.KeyType is { } key && _scalars.TryGetValue(key, out var scalar)
                ? scalar.BaseDslType
                : type.KeyType;

        return new ReferenceModel(
            nameToken.Text,
            type.Name,
            type.Kind,
            keyType,
            IsRequired: false,
            _tokens.LocationOf(target),
            NameLocation: _tokens.LocationOf(nameToken)
        )
        {
            Alias = alias,
        };
    }

    // The type of a key or of an element: a name, which a broken alias and an alias of a collection do not give.
    private string? TypeInside(Token written)
    {
        switch (AliasOf(written.Text))
        {
            case null:
                return written.Text;
            case { Type: { IsCollection: false } type }:
                return type.Name;
            case { Type: not null }:
                _tokens.Report(
                    DiagnosticDescriptors.SyntaxError,
                    _tokens.LocationOf(written),
                    $"'{written.Text}' is a collection, and a collection takes none"
                );

                return null;
            default:
                return null;
        }
    }

    // The annotations and the ';' of a collection, which `reference` declares without them.
    private void EndCollection(
        string entity,
        Token first,
        ReferenceModel reference,
        IReadOnlyList<Annotation> annotations,
        EntityMembers members
    )
    {
        var name = reference.Name;
        var kind = reference.Kind;

        var removed = annotations.Where(x => RemovedAnnotationNames.Is(x.Name)).ToList();

        DeclarationAnnotations.Read(
            _tokens,
            [.. annotations.Except(removed)],
            new AnnotationTarget(DeclarationKind.Collection, name, entity)
        );

        var declaration = $"{name}: {_tokens.TextFrom(first)}";
        var (parentheses, declared) = CollectionOptions.Read(_tokens, kind);

        var options = RemovedCollectionAnnotation.Declare(
            _tokens,
            removed,
            parentheses,
            kind,
            declaration,
            declared
        );

        if (_tokens.Current.Kind == TokenKind.LeftBrace)
        {
            var location = _tokens.LocationOf(_tokens.Current);
            var type = _tokens.TextFrom(first);
            ReadRemovedBlock();
            ReportRemoved(location, "{ … }", $"'{name}: {type};'");
        }
        else
        {
            _tokens.Expect(TokenKind.Semicolon, "';' after the member declaration");
        }

        members.References.Add(
            reference with
            {
                Order = options.Order,
                Key = options.Key,
                Owner = options.Owner,
                IsOptionRefused = options.IsRefused,
            }
        );
    }

    private RemovedBlock ReadRemovedBlock()
    {
        _tokens.Advance(); // '{'
        var statements = new List<RemovedStatement>();

        while (_tokens.Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile))
        {
            if (RemovedStatement.StartsAt(_tokens))
            {
                if (RemovedStatement.Read(_tokens) is { } statement)
                {
                    statements.Add(statement);
                }
            }
            else
            {
                _tokens.Error(
                    $"unexpected '{TokenStream.Describe(_tokens.Current)}'; a member ends in ';'"
                );

                _tokens.Advance();
                _tokens.SkipStatement();
            }
        }

        _tokens.Expect(TokenKind.RightBrace, "'}' to close the block");

        return new RemovedBlock(statements);
    }

    // `primary`, `concurrency` or `db("…")` after the type of a member (removed in 012).
    private bool IsRemovedModifier() =>
        _tokens.IsKeyword("primary") || _tokens.IsKeyword("concurrency") || _tokens.IsKeyword("db");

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
        _tokens.Report(DiagnosticDescriptors.RemovedDeclarationSyntax, location, removed, newText);

    private void RefuseDangling(IReadOnlyList<Annotation> annotations)
    {
        if (_isLost)
        {
            return;
        }

        foreach (var annotation in annotations)
        {
            _tokens.Report(
                DiagnosticDescriptors.AnnotationWithoutDeclaration,
                annotation.Location,
                annotation.Name
            );
        }
    }

    private static void AddEntity(EntityModel? entity, List<EntityModel> entities)
    {
        if (entity is not null)
        {
            entities.Add(entity);
        }
    }

    // The annotations already written, then those that the old block says, each followed by a space.
    private static string Joined(IReadOnlyList<Annotation> annotations, RemovedBlock block) =>
        string.Concat(
            annotations
                .Select(x => x.Text)
                .Concat(block.Statements.Select(x => x.NewText).Where(x => x.Length > 0))
                .Distinct()
                .Select(x => x + " ")
        );

    // The report of an old form in an entity, given whether the entity takes a statement about its members.
    private sealed record WaitingReport(
        EntityModel Entity,
        System.Action<System.Func<ConstraintModel, bool>> Report
    );

    // What one entity declares, before and after its bases are composed into it.
    private sealed class EntityMembers
    {
        /// <summary>The words that declare them, for the texts that say where something is written.</summary>
        public string Declaration { get; init; } = string.Empty;

        public List<PropertyModel> Properties { get; } = [];

        public List<ReferenceModel> References { get; } = [];

        public List<ConstraintModel> Constraints { get; } = [];

        // The reports of its old forms, which wait for the entity to be whole.
        public List<System.Action<System.Func<ConstraintModel, bool>>> Reports { get; } = [];

        public static EntityMembers Of(EntityModel entity)
        {
            var members = new EntityMembers();
            members.Properties.AddRange(entity.Properties);
            members.References.AddRange(entity.References);
            members.Constraints.AddRange(entity.Constraints);

            return members;
        }

        // Marks what a trait declares itself, before what it extends is composed into it.
        public void DeclaredByTrait(string trait)
        {
            Mark(Properties, x => x with { Trait = trait });
            Mark(References, x => x with { Trait = trait });
            Mark(Constraints, x => x with { Trait = trait });
        }

        private static void Mark<T>(List<T> declared, System.Func<T, T> marked)
        {
            for (var i = 0; i < declared.Count; i++)
            {
                declared[i] = marked(declared[i]);
            }
        }
    }
}
