using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Result of parsing one GoodbQL schema file.</summary>
/// <param name="ModuleName">The declared module name (or <c>Goodb.Generated</c> when omitted).</param>
/// <param name="Entities">The parsed entities.</param>
/// <param name="Diagnostics">Syntax/type diagnostics collected during parsing.</param>
/// <param name="ModuleSchema">The database schema that <c>@schema("…")</c> gives the module, or none.</param>
internal readonly record struct ParseResult(
    string ModuleName,
    IReadOnlyList<EntityModel> Entities,
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    string? ModuleSchema = null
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

    // Whether a member of a value type takes a constraint, for the old forms to suggest only what is taken. The rules
    // of types are those of the schema, which knows the parser and is not known by it.
    private readonly System.Func<ConstraintModel, PropertyModel, bool> _takes;

    // Whether the members of an entity take what a statement about them says. It takes every member, and the keys of
    // the entities referred to, so the old forms are reported when the whole file has been read.
    private readonly System.Func<
        ConstraintModel,
        EntityModel,
        IReadOnlyList<EntityModel>,
        bool
    > _takesOverEntity;

    private readonly List<WaitingReport> _waiting = [];

    private string? _moduleSchema;

    // Past a token that starts no declaration, an annotation says nothing more about what is wrong.
    private bool _isLost;

    private SchemaParser(
        string filePath,
        string text,
        System.Func<ConstraintModel, PropertyModel, bool> takes,
        System.Func<ConstraintModel, EntityModel, IReadOnlyList<EntityModel>, bool> takesOverEntity
    )
    {
        _tokens = new TokenStream(filePath, text, _diagnostics);
        _takes = takes;
        _takesOverEntity = takesOverEntity;
    }

    public static ParseResult Parse(
        string filePath,
        string text,
        System.Func<ConstraintModel, PropertyModel, bool> takes,
        System.Func<ConstraintModel, EntityModel, IReadOnlyList<EntityModel>, bool> takesOverEntity
    ) => new SchemaParser(filePath, text, takes, takesOverEntity).ParseSchema();

    private ParseResult ParseSchema()
    {
        var moduleName = "Goodb.Generated";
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

        return new ParseResult(moduleName, entities, _diagnostics, _moduleSchema);
    }

    // module := annotation* 'module' name ';'
    // What is wrong with the declaration itself is the UnitParser's to say: it reads the same text.
    private string ParseModule(IReadOnlyList<Annotation> annotations)
    {
        _tokens.Advance(); // 'module'
        var name = "Goodb.Generated";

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
            AddEntity(ParseEntity(annotations, isAbstract: false), entities);
        }
        else if (_tokens.IsKeyword("abstract"))
        {
            _tokens.Advance();

            if (_tokens.IsKeyword("entity"))
            {
                AddEntity(ParseEntity(annotations, isAbstract: true), entities);
            }
            else
            {
                RefuseDangling(annotations);
                _tokens.Error("expected 'entity' after 'abstract'");
            }
        }
        else if (_tokens.IsKeyword("scalar"))
        {
            ParseScalar(annotations);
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

    // entity := annotation* ['abstract'] 'entity' name ['extending' name, …] '{' (annotation* member)* '}'
    private EntityModel? ParseEntity(IReadOnlyList<Annotation> annotations, bool isAbstract)
    {
        _tokens.Advance(); // 'entity'

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error("expected an entity name after 'entity'");

            return null;
        }

        var nameToken = _tokens.Advance();
        var name = nameToken.Text;
        var extends = ParseExtends();
        var kind = isAbstract ? DeclarationKind.AbstractEntity : DeclarationKind.Entity;

        var declared = DeclarationAnnotations.Read(
            _tokens,
            annotations,
            new AnnotationTarget(kind, name)
        );

        var (table, schema) = ParseRemovedTable(name, isAbstract);

        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' to open the entity body"))
        {
            return null;
        }

        var members = new EntityMembers();
        members.Constraints.AddRange(declared.Constraints);
        ParseEntityBody(name, members);
        _tokens.Expect(TokenKind.RightBrace, "'}' to close the entity body");

        var flattened = Flatten(name, nameToken, extends, members);

        var model = new EntityModel(
            name,
            new EquatableArray<PropertyModel>([.. flattened.Properties]),
            new EquatableArray<ReferenceModel>([.. flattened.References]),
            declared.Table ?? table,
            IsAbstract: isAbstract,
            Extends: new EquatableArray<string>([.. extends]),
            Constraints: new EquatableArray<ConstraintModel>([.. flattened.Constraints]),
            SchemaOverride: declared.Schema ?? schema ?? _moduleSchema,
            NameLocation: _tokens.LocationOf(nameToken)
        );

        _entitiesByName[name] = model;

        return model;
    }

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

            extends.Add(_tokens.Advance().Text);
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
                ParseRemovedEntityStatement(entity, members);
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

    private void ParseRemovedEntityStatement(string entity, EntityMembers members)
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

        _waiting.Add(
            new WaitingReport(
                entity,
                takes =>
                    ReportRemoved(
                        removed.Location,
                        keyword,
                        NewPlaceOf(entity, keyword, removed.HeldTo(takes))
                    )
            )
        );
    }

    private void ReportWhatWaitsForTheEntities(IReadOnlyList<EntityModel> entities)
    {
        foreach (var waiting in _waiting)
        {
            var entity = _entitiesByName[waiting.Entity];
            waiting.Report(x => _takesOverEntity(x, entity, entities));
        }
    }

    // Where the annotation that replaces a statement of an entity is written.
    private static string NewPlaceOf(string entity, string keyword, RemovedStatement removed)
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
            : $"'{removed.NewText}' before 'entity {entity}'";
    }

    // Inheritance (US5): inherited members + constraints from each base are composed into this entity's single
    // table. Bases are looked up among already-parsed entities (so a cycle or forward reference simply isn't
    // found). A duplicate member name → ORM034.
    private EntityMembers Flatten(
        string entity,
        Token nameToken,
        IReadOnlyList<string> extends,
        EntityMembers own
    )
    {
        var flattened = new EntityMembers();
        var names = new HashSet<string>(System.StringComparer.Ordinal);

        void Add(IEnumerable<PropertyModel> properties, IEnumerable<ReferenceModel> references)
        {
            foreach (var property in properties)
            {
                if (Claim(property.Name))
                {
                    flattened.Properties.Add(property);
                }
            }

            foreach (var reference in references)
            {
                if (Claim(reference.Name))
                {
                    flattened.References.Add(reference);
                }
            }
        }

        bool Claim(string member)
        {
            if (names.Add(member))
            {
                return true;
            }

            ReportInheritanceConflict(entity, $"duplicate member '{member}'", nameToken);

            return false;
        }

        foreach (var baseName in extends)
        {
            if (!_entitiesByName.TryGetValue(baseName, out var baseEntity))
            {
                ReportInheritanceConflict(
                    entity,
                    $"unknown or not-yet-declared base '{baseName}'",
                    nameToken
                );

                continue;
            }

            Add(baseEntity.Properties, baseEntity.References);
            flattened.Constraints.AddRange(baseEntity.Constraints);
        }

        Add(own.Properties, own.References);
        flattened.Constraints.AddRange(own.Constraints);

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
        var baseType = baseToken.Text;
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
            ReportRemoved(location, "{ … }", NewScalarText(name, baseType, annotations, held));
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
                baseType
            );

            return;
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
        var nameToken = _tokens.Advance();
        var name = nameToken.Text;

        if (!_tokens.Expect(TokenKind.Colon, "':' between the member name and its type"))
        {
            _tokens.SkipStatement();

            return;
        }

        if (
            _tokens.Current.Kind == TokenKind.Identifier
            && TryCollectionKind(_tokens.Current.Text, out var collectionKind)
            && _tokens.Peek.Kind == TokenKind.LeftAngle
        )
        {
            ParseCollectionReference(entity, nameToken, collectionKind, annotations, members);

            return;
        }

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error("expected a type or target entity");
            _tokens.SkipStatement();

            return;
        }

        var typeToken = _tokens.Advance();
        var typeName = typeToken.Text;
        var isNullable = _tokens.Accept(TokenKind.Question);
        var scalar = _scalars.TryGetValue(typeName, out var found) ? found : null;
        var valueType = scalar?.BaseDslType ?? typeName;
        var isReference = !TypeMap.TryMap(valueType, out _) && !char.IsLower(typeName[0]);

        var block = EndMember(
            entity,
            name,
            _tokens.TextFrom(typeToken),
            annotations,
            isReference ? null : valueType
        );

        // A key of several members, written in the block of one, is of the entity.
        members.Constraints.AddRange(new RemovedBlock(block.OfTheEntity()).Constraints());

        // Known value type → property; lowercase unknown → likely a mistyped value type (ORM003);
        // PascalCase → single reference (validated against the entity set → ORM002 if undefined).
        if (TypeMap.TryMap(valueType, out var clrType))
        {
            var declared = DeclarationAnnotations.Read(
                _tokens,
                annotations,
                new AnnotationTarget(DeclarationKind.Member, name, entity)
            );

            // A member of a custom scalar inherits its constraints, ahead of its own.
            ConstraintModel[] constraints =
            [
                .. (IEnumerable<ConstraintModel>?)scalar?.Constraints ?? [],
                .. declared.Constraints,
                .. block.OfTheMember().Constraints(),
            ];

            members.Properties.Add(
                new PropertyModel(
                    name,
                    valueType,
                    clrType,
                    isNullable,
                    constraints.Any(x => x.Kind == ConstraintKind.Primary),
                    constraints.Any(x => x.Kind == ConstraintKind.Concurrency),
                    declared.Column ?? block.Column,
                    new EquatableArray<ConstraintModel>(constraints),
                    _tokens.LocationOf(nameToken)
                )
                {
                    IsGenerated = declared.IsGenerated,
                    Default = declared.Default,
                }
            );

            return;
        }

        if (typeName.Length > 0 && char.IsLower(typeName[0]))
        {
            _tokens.Report(
                DiagnosticDescriptors.UnknownPropertyType,
                _tokens.LocationOf(typeToken),
                name,
                typeName
            );

            return;
        }

        var onReference = DeclarationAnnotations.Read(
            _tokens,
            annotations,
            new AnnotationTarget(DeclarationKind.Reference, name, entity)
        );

        members.References.Add(
            new ReferenceModel(
                name,
                typeName,
                ReferenceKind.Ref,
                KeyType: null,
                IsRequired: !isNullable,
                _tokens.LocationOf(typeToken),
                onReference.Column ?? block.Column,
                _tokens.LocationOf(nameToken)
            )
        );
    }

    // The ';' of a member, or what stood there before annotations: a block, or the modifiers removed in 012.
    private RemovedBlock EndMember(
        string entity,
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

            _waiting.Add(
                new WaitingReport(
                    entity,
                    takes =>
                        ReportRemoved(
                            location,
                            removed,
                            NewMemberText(
                                entity,
                                $"{name}: {type};",
                                annotations,
                                held.HeldTo(takes),
                                isReference: valueType is null
                            )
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
        string entity,
        string declaration,
        IReadOnlyList<Annotation> annotations,
        RemovedBlock block,
        bool isReference
    )
    {
        var staying = block.OfTheMember().Statements;
        var refused = staying
            .Where(x => isReference && x.Constraint is not null && x.Refusal is null)
            .ToList();

        var member =
            $"'{Joined(annotations, new RemovedBlock([.. staying.Except(refused)]))}{declaration}'";

        var moved = string.Join(
            " ",
            block.OfTheEntity().Select(x => x.NewText).Where(x => x.Length > 0)
        );

        var text = moved.Length == 0 ? member : $"{member} and '{moved}' before 'entity {entity}'";

        return WithoutTheUnsaid(Without(text, refused, "a reference"), block);
    }

    private void ParseCollectionReference(
        string entity,
        Token nameToken,
        ReferenceKind kind,
        IReadOnlyList<Annotation> annotations,
        EntityMembers members
    )
    {
        var name = nameToken.Text;
        var first = _tokens.Advance(); // the collection kind
        _tokens.Expect(TokenKind.LeftAngle, "'<' after the collection kind");

        string? keyType = null;

        if (kind == ReferenceKind.Map)
        {
            if (_tokens.Current.Kind != TokenKind.Identifier)
            {
                _tokens.Error("expected a map key type");
                _tokens.SkipStatement();

                return;
            }

            var written = _tokens.Advance().Text;

            // A custom scalar counts as its base, as the type of a member does.
            keyType = _scalars.TryGetValue(written, out var scalar) ? scalar.BaseDslType : written;
            _tokens.Expect(TokenKind.Comma, "',' between the map key and value types");
        }

        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            _tokens.Error("expected a target entity");
            _tokens.SkipStatement();

            return;
        }

        var targetToken = _tokens.Advance();
        _tokens.Expect(TokenKind.RightAngle, "'>' to close the collection type");

        var declared = DeclarationAnnotations.Read(
            _tokens,
            annotations,
            new AnnotationTarget(DeclarationKind.Collection, name, entity) { Collection = kind }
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
            new ReferenceModel(
                name,
                targetToken.Text,
                kind,
                keyType,
                IsRequired: false,
                _tokens.LocationOf(targetToken),
                NameLocation: _tokens.LocationOf(nameToken)
            )
            {
                Order = declared.Order,
                Key = declared.Key,
                IsAnnotationRefused =
                    declared.Order is null
                    && declared.Key is null
                    && annotations.Any(x => AnnotationCatalog.Find(x.Name)?.Collection == kind),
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

    private static bool TryCollectionKind(string text, out ReferenceKind kind)
    {
        switch (text)
        {
            case "Set":
                kind = ReferenceKind.Set;
                return true;
            case "List":
                kind = ReferenceKind.List;
                return true;
            case "Bag":
                kind = ReferenceKind.Bag;
                return true;
            case "Map":
                kind = ReferenceKind.Map;
                return true;
            default:
                kind = ReferenceKind.Ref;
                return false;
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
        string Entity,
        System.Action<System.Func<ConstraintModel, bool>> Report
    );

    // What one entity declares, before and after its bases are composed into it.
    private sealed class EntityMembers
    {
        public List<PropertyModel> Properties { get; } = [];

        public List<ReferenceModel> References { get; } = [];

        public List<ConstraintModel> Constraints { get; } = [];
    }
}
