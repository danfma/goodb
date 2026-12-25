using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>Result of parsing one GoodbQL schema file.</summary>
/// <param name="ModuleName">The declared module name (or <c>Goodb.Generated</c> when omitted).</param>
/// <param name="Entities">The parsed entities.</param>
/// <param name="Diagnostics">Syntax/type diagnostics collected during parsing.</param>
/// <param name="ModuleSchema">The database schema that <c>db("…")</c> gives the module, or none.</param>
internal readonly record struct ParseResult(
    string ModuleName,
    IReadOnlyList<EntityModel> Entities,
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    string? ModuleSchema = null
);

/// <summary>
/// Hand-written recursive-descent parser for the GoodbQL v1 schema grammar (FR-047): a module
/// declaration and entity declarations whose members use a unified <c>name: [multi] Type[?]</c> form.
/// A member typed as a known value type is a property; otherwise it is a link. Members are required by
/// default; a trailing <c>?</c> makes them optional. Emits located diagnostics (ORM001 syntax, ORM003
/// unknown type) and recovers to the next member boundary.
/// </summary>
internal sealed class SchemaParser
{
    private readonly string _filePath;
    private readonly List<Token> _tokens;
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
    private string? _moduleSchema;
    private int _pos;

    private SchemaParser(string filePath, List<Token> tokens)
    {
        _filePath = filePath;
        _tokens = tokens;
    }

    public static ParseResult Parse(string filePath, string text)
    {
        var parser = new SchemaParser(filePath, Lexer.Tokenize(text));
        return parser.ParseSchema();
    }

    private Token Current => _tokens[_pos];

    private bool IsKeyword(string keyword) =>
        Current.Kind == TokenKind.Identifier && Current.Text == keyword;

    private ParseResult ParseSchema()
    {
        var moduleName = "Goodb.Generated";
        var entities = new List<EntityModel>();

        // What is wrong with the declaration of the module is the UnitParser's to say: it reads the same text.
        if (IsKeyword("module"))
        {
            _pos++;

            if (Current.Kind == TokenKind.Identifier)
            {
                moduleName = Current.Text;
                _pos++;
                _moduleSchema = TryParseDbNames(most: 1) is [var schema] ? schema : null;
            }
        }

        while (Current.Kind != TokenKind.EndOfFile)
        {
            if (IsKeyword("entity"))
            {
                var entity = ParseEntity(isAbstract: false);
                if (entity is not null)
                {
                    entities.Add(entity);
                }
            }
            else if (IsKeyword("abstract"))
            {
                _pos++; // 'abstract'
                if (IsKeyword("entity"))
                {
                    var entity = ParseEntity(isAbstract: true);
                    if (entity is not null)
                    {
                        entities.Add(entity);
                    }
                }
                else
                {
                    Error("expected 'entity' after 'abstract'");
                }
            }
            else if (IsKeyword("scalar"))
            {
                ParseScalar();
            }
            else if (
                IsKeyword("query")
                || IsKeyword("mutation")
                || IsKeyword("command")
                || IsKeyword("group")
            )
            {
                // Units (queries/mutations) share the unified .goql file; they are owned by the UnitParser.
                // Skip their balanced { … } body here so a single file can hold both schema and units.
                SkipUnitDeclaration();
            }
            else
            {
                // The UnitParser reads the same text, and says what stands where no declaration does.
                _pos++;
            }
        }

        return new ParseResult(moduleName, entities, _diagnostics, _moduleSchema);
    }

    /// <summary>
    /// Skips a foreign top-level unit declaration (<c>query</c>/<c>mutation</c>/<c>command</c>) that lives in
    /// the same unified <c>.goql</c> file: advances past its balanced <c>{ … }</c> body. Balances nested braces
    /// so shapes (<c>select { … }</c>) don't terminate the skip early.
    /// </summary>
    private void SkipUnitDeclaration()
    {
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

            _pos++;
        }
    }

    private EntityModel? ParseEntity(bool isAbstract)
    {
        _pos++; // 'entity'
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected an entity name after 'entity'");
            return null;
        }

        var name = Current.Text;
        var nameToken = Current;
        _pos++;

        // Optional inheritance: `entity Y extending A, B { … }` (US5). Bases must be declared earlier.
        var extends = new List<string>();
        if (IsKeyword("extending"))
        {
            _pos++; // 'extending'
            do
            {
                if (Current.Kind == TokenKind.Identifier)
                {
                    extends.Add(Current.Text);
                    _pos++;
                }
                else
                {
                    Error("expected a base entity name after 'extending'");
                    break;
                }
            } while (Current.Kind == TokenKind.Comma && (_pos++ >= 0));
        }

        // Optional explicit table name: `entity RecentPost db("recent_post") { … }` (FR-054).
        // One name is the table, in the schema of the module; two are the schema and the table.
        var dbNames = TryParseDbNames(most: 2);
        var nameOverride = dbNames is [.., var tableName] ? tableName : null;
        var schemaOverride = dbNames.Count > 1 ? dbNames[0] : _moduleSchema;

        if (!Expect(TokenKind.LeftBrace, "'{' to open the entity body"))
        {
            return null;
        }

        var properties = new List<PropertyModel>();
        var references = new List<ReferenceModel>();
        var entityConstraints = new List<ConstraintModel>();
        var entityAnnotations = new List<AnnotationModel>();

        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            // Entity-level constraint/annotation: `constraint …;` / `annotation …;` (not a member,
            // which would be `name :`). Distinguish by the following token not being a colon.
            if (IsKeyword("constraint") && Peek().Kind != TokenKind.Colon)
            {
                ParseConstraintStatement(entityConstraints, entityLevel: true);
            }
            else if (IsKeyword("annotation") && Peek().Kind != TokenKind.Colon)
            {
                ParseAnnotationStatement(entityAnnotations);
            }
            else if (Current.Kind == TokenKind.Identifier)
            {
                ParseMember(properties, references);
            }
            else
            {
                Error($"unexpected '{Describe(Current)}' in entity body");
                RecoverToMemberEnd();
            }
        }

        Expect(TokenKind.RightBrace, "'}' to close the entity body");

        // Flatten inheritance (US5): inherited members + constraints from each base are composed into
        // this entity's single table. Bases are looked up among already-parsed entities (so a cycle
        // or forward reference simply isn't found). A duplicate member name → ORM034.
        var finalProps = new List<PropertyModel>();
        var finalRefs = new List<ReferenceModel>();
        var finalConstraints = new List<ConstraintModel>();
        var finalAnnotations = new List<AnnotationModel>();
        var memberNames = new HashSet<string>(System.StringComparer.Ordinal);

        void AddProp(PropertyModel p)
        {
            if (!memberNames.Add(p.Name))
            {
                ReportInheritanceConflict(name, $"duplicate member '{p.Name}'", nameToken);
                return;
            }

            finalProps.Add(p);
        }

        void AddRef(ReferenceModel r)
        {
            if (!memberNames.Add(r.Name))
            {
                ReportInheritanceConflict(name, $"duplicate member '{r.Name}'", nameToken);
                return;
            }

            finalRefs.Add(r);
        }

        foreach (var baseName in extends)
        {
            if (!_entitiesByName.TryGetValue(baseName, out var baseEntity))
            {
                ReportInheritanceConflict(
                    name,
                    $"unknown or not-yet-declared base '{baseName}'",
                    nameToken
                );
                continue;
            }

            foreach (var p in baseEntity.Properties)
            {
                AddProp(p);
            }

            foreach (var r in baseEntity.References)
            {
                AddRef(r);
            }

            finalConstraints.AddRange(baseEntity.Constraints);
            finalAnnotations.AddRange(baseEntity.Annotations);
        }

        foreach (var p in properties)
        {
            AddProp(p);
        }

        foreach (var r in references)
        {
            AddRef(r);
        }

        finalConstraints.AddRange(entityConstraints);
        finalAnnotations.AddRange(entityAnnotations);

        var model = new EntityModel(
            name,
            new EquatableArray<PropertyModel>([.. finalProps]),
            new EquatableArray<ReferenceModel>([.. finalRefs]),
            nameOverride,
            IsAbstract: isAbstract,
            Extends: new EquatableArray<string>([.. extends]),
            Constraints: new EquatableArray<ConstraintModel>([.. finalConstraints]),
            Annotations: new EquatableArray<AnnotationModel>([.. finalAnnotations]),
            SchemaOverride: schemaOverride
        );
        _entitiesByName[name] = model;
        return model;
    }

    private void ReportInheritanceConflict(string entity, string detail, Token at) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InheritanceConflict,
                LocationOf(at),
                new EquatableArray<string>([entity, detail])
            )
        );

    // scalar_decl := 'scalar' Name 'extending' Base '{' (constraint_stmt | annotation_stmt)* '}'
    private void ParseScalar()
    {
        _pos++; // 'scalar'
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a scalar type name after 'scalar'");
            return;
        }

        var nameToken = Current;
        var name = Current.Text;
        _pos++;

        if (!IsKeyword("extending"))
        {
            Error("expected 'extending' after the scalar name");
            return;
        }

        _pos++; // 'extending'
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a base type after 'extending'");
            return;
        }

        var baseType = Current.Text;
        var baseToken = Current;
        _pos++;

        var constraints = new List<ConstraintModel>();
        var annotations = new List<AnnotationModel>();
        ParseMemberBlock(constraints, annotations);

        // The base must be a known value type (ORM033 otherwise).
        if (!TypeMap.TryMap(baseType, out _))
        {
            _diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.UnknownScalarBase,
                    LocationOf(baseToken),
                    new EquatableArray<string>([name, baseType])
                )
            );
            return;
        }

        _scalars[name] = new ScalarTypeModel(
            name,
            baseType,
            new EquatableArray<ConstraintModel>([.. constraints]),
            LocationOf(nameToken)
        );
    }

    // Optional `db("name")` override (FR-054); returns the literal name or null when absent.
    // The quoted names of `db("…")`, none when it is not written. An empty name is an error, save where it stands alone
    // for the table of an entity, which has always meant no name of its own.
    private List<string> TryParseDbNames(int most)
    {
        var names = new List<string>();

        if (!IsKeyword("db") || Peek().Kind != TokenKind.LeftParen)
        {
            return names;
        }

        _pos++; // 'db'
        _pos++; // '('

        while (true)
        {
            if (Current.Kind != TokenKind.String)
            {
                Error("expected a quoted database name inside db(\"…\")");

                break;
            }

            names.Add(Current.Text);
            _pos++;

            if (names.Count == most || Current.Kind != TokenKind.Comma)
            {
                break;
            }

            _pos++; // ','
        }

        Expect(TokenKind.RightParen, "')' to close the db(\"…\") override");

        if ((most == 1 || names.Count > 1) && names.Any(string.IsNullOrEmpty))
        {
            Error("a database name cannot be empty");
        }

        return [.. names.Where(x => !string.IsNullOrEmpty(x))];
    }

    // member  := name ':' typeExpr modifier* ';'
    // typeExpr := ('Set'|'List'|'Bag') '<' Target '>' | 'Map' '<' Key ',' Target '>' | Type ['?']
    private void ParseMember(List<PropertyModel> properties, List<ReferenceModel> references)
    {
        var name = Current.Text;
        var nameLocation = LocationOf(Current);
        _pos++;

        if (!Expect(TokenKind.Colon, "':' between the member name and its type"))
        {
            RecoverToMemberEnd();
            return;
        }

        // Collection reference: Set/List/Bag/Map '<' ... '>'
        if (
            Current.Kind == TokenKind.Identifier
            && TryCollectionKind(Current.Text, out var collectionKind)
            && Peek().Kind == TokenKind.LeftAngle
        )
        {
            ParseCollectionReference(name, nameLocation, collectionKind, references);
            return;
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a type or target entity");
            RecoverToMemberEnd();
            return;
        }

        var typeToken = Current;
        var typeName = typeToken.Text;
        _pos++;

        var isNullable = false;
        if (Current.Kind == TokenKind.Question)
        {
            isNullable = true;
            _pos++;
        }

        // Terminator: a `{ constraint…; annotation…; }` block, a bare ';', or a removed legacy modifier.
        var constraints = new List<ConstraintModel>();
        var annotations = new List<AnnotationModel>();
        if (Current.Kind == TokenKind.LeftBrace)
        {
            ParseMemberBlock(constraints, annotations);
        }
        else if (IsLegacyModifier(out var legacy))
        {
            var suggestion =
                legacy == "db" ? "{ annotation column(\"…\"); }" : $"{{ constraint {legacy}; }}";
            _diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.RemovedModifierSyntax,
                    LocationOf(Current),
                    new EquatableArray<string>([legacy, suggestion])
                )
            );
            RecoverToMemberEnd();
            return;
        }
        else
        {
            Expect(TokenKind.Semicolon, "';' or a '{ … }' constraint block after the member");
        }

        // Derive identity/concurrency flags + resolved column name from the block.
        var isPrimary = false;
        var isConcurrency = false;
        foreach (var c in constraints)
        {
            if (c.Kind == ConstraintKind.Primary)
            {
                isPrimary = true;
            }
            else if (c.Kind == ConstraintKind.Concurrency)
            {
                isConcurrency = true;
            }
        }

        var nameOverride = ColumnNameFrom(annotations);

        // Custom scalar (US4): a member typed with a declared scalar is a value property of the
        // scalar's base type that inherits the scalar's constraints (scalar's first, then the
        // member's). Scalars must be declared before use.
        if (
            _scalars.TryGetValue(typeName, out var scalar)
            && TypeMap.TryMap(scalar.BaseDslType, out var scalarClr)
        )
        {
            var combined = new List<ConstraintModel>();
            foreach (var sc in scalar.Constraints)
            {
                combined.Add(sc);
            }

            combined.AddRange(constraints);

            var scalarPrimary = isPrimary;
            var scalarConcurrency = isConcurrency;
            foreach (var c in scalar.Constraints)
            {
                if (c.Kind == ConstraintKind.Primary)
                {
                    scalarPrimary = true;
                }
                else if (c.Kind == ConstraintKind.Concurrency)
                {
                    scalarConcurrency = true;
                }
            }

            properties.Add(
                new PropertyModel(
                    name,
                    scalar.BaseDslType,
                    scalarClr,
                    isNullable,
                    scalarPrimary,
                    scalarConcurrency,
                    nameOverride,
                    new EquatableArray<ConstraintModel>([.. combined]),
                    new EquatableArray<AnnotationModel>([.. annotations]),
                    nameLocation
                )
            );
            return;
        }

        // Known value type → property; lowercase unknown → likely a mistyped value type (ORM003);
        // PascalCase → single reference (validated against the entity set → ORM002 if undefined).
        if (TypeMap.TryMap(typeName, out var clrType))
        {
            properties.Add(
                new PropertyModel(
                    name,
                    typeName,
                    clrType,
                    isNullable,
                    isPrimary,
                    isConcurrency,
                    nameOverride,
                    new EquatableArray<ConstraintModel>([.. constraints]),
                    new EquatableArray<AnnotationModel>([.. annotations]),
                    nameLocation
                )
            );
            return;
        }

        if (typeName.Length > 0 && char.IsLower(typeName[0]))
        {
            _diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.UnknownPropertyType,
                    LocationOf(typeToken),
                    new EquatableArray<string>([name, typeName])
                )
            );
            return;
        }

        // Reference: it takes the column annotation (027), and constraints are out of scope (FR-016 → ORM036).
        if (constraints.Count > 0)
        {
            ReportInvalidTarget(
                typeToken,
                $"constraints are not supported on reference member '{name}'"
            );
        }

        references.Add(
            new ReferenceModel(
                name,
                typeName,
                ReferenceKind.Ref,
                KeyType: null,
                IsRequired: !isNullable,
                LocationOf(typeToken),
                nameOverride,
                new EquatableArray<AnnotationModel>([.. annotations]),
                nameLocation
            )
        );
    }

    private void ParseCollectionReference(
        string name,
        LocationInfo nameLocation,
        ReferenceKind kind,
        List<ReferenceModel> references
    )
    {
        _pos++; // collection-kind identifier
        Expect(TokenKind.LeftAngle, "'<' after the collection kind");

        string? keyType = null;
        if (kind == ReferenceKind.Map)
        {
            if (Current.Kind != TokenKind.Identifier)
            {
                Error("expected a map key type");
                RecoverToMemberEnd();
                return;
            }

            keyType = Current.Text;
            _pos++;
            Expect(TokenKind.Comma, "',' between the map key and value types");
        }

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a target entity");
            RecoverToMemberEnd();
            return;
        }

        var targetToken = Current;
        _pos++;

        Expect(TokenKind.RightAngle, "'>' to close the collection type");
        if (Current.Kind == TokenKind.LeftBrace)
        {
            RefuseCollectionBlock(name, targetToken);
        }
        else
        {
            Expect(TokenKind.Semicolon, "';' after the member declaration");
        }

        references.Add(
            new ReferenceModel(
                name,
                targetToken.Text,
                kind,
                keyType,
                IsRequired: false,
                LocationOf(targetToken),
                NameLocation: nameLocation
            )
        );
    }

    // A collection has no column to name and no value to constrain.
    private void RefuseCollectionBlock(string name, Token target)
    {
        var constraints = new List<ConstraintModel>();
        var annotations = new List<AnnotationModel>();
        ParseMemberBlock(constraints, annotations);

        if (constraints.Count > 0 || annotations.Count > 0)
        {
            ReportInvalidTarget(
                target,
                $"constraints and annotations are not supported on collection member '{name}', which has no column"
            );
        }
    }

    private void ReportInvalidTarget(Token at, string detail) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidAnnotationOrTarget,
                LocationOf(at),
                new EquatableArray<string>([detail])
            )
        );

    // A removed legacy member modifier (Feature 012 clean break, FR-012): `primary`, `concurrency`,
    // or trailing `db("…")`. Detected so we can emit a migration diagnostic (ORM035).
    private bool IsLegacyModifier(out string modifier)
    {
        if (
            Current.Kind == TokenKind.Identifier
            && Current.Text is "primary" or "concurrency" or "db"
        )
        {
            modifier = Current.Text;
            return true;
        }

        modifier = string.Empty;
        return false;
    }

    // The DB column name carried by a `column("…")` annotation, if present.
    private static string? ColumnNameFrom(List<AnnotationModel> annotations)
    {
        foreach (var a in annotations)
        {
            if (a.Name == "column" && a.Args.Count > 0)
            {
                return a.Args[0].Value;
            }
        }

        return null;
    }

    // member block := '{' (constraint_stmt | annotation_stmt)* '}'
    private void ParseMemberBlock(
        List<ConstraintModel> constraints,
        List<AnnotationModel> annotations
    )
    {
        Expect(TokenKind.LeftBrace, "'{' to open the member block");
        while (Current.Kind != TokenKind.RightBrace && Current.Kind != TokenKind.EndOfFile)
        {
            if (IsKeyword("constraint"))
            {
                ParseConstraintStatement(constraints, entityLevel: false);
            }
            else if (IsKeyword("annotation"))
            {
                ParseAnnotationStatement(annotations);
            }
            else
            {
                Error($"unexpected '{Describe(Current)}'; expected 'constraint' or 'annotation'");
                RecoverToStatementEnd();
            }
        }

        Expect(TokenKind.RightBrace, "'}' to close the member block");
    }

    // constraint_stmt := 'constraint' name [ '(' args ')' ] [ 'on' '(' members ')' ] [ 'as' name ] ';'
    private void ParseConstraintStatement(List<ConstraintModel> constraints, bool entityLevel)
    {
        _pos++; // 'constraint'
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected a constraint name after 'constraint'");
            RecoverToStatementEnd();
            return;
        }

        var nameToken = Current;
        var cname = Current.Text;
        _pos++;

        var args = new List<ConstraintArg>();
        var checkTokens = new List<CheckToken>();
        if (Current.Kind == TokenKind.LeftParen)
        {
            if (cname == "check")
            {
                ParseCheckTokens(checkTokens);
            }
            else
            {
                ParseArgList(args);
            }
        }

        var targets = new List<string>();
        if (IsKeyword("on"))
        {
            _pos++; // 'on'
            ParseOnTargets(targets);
        }

        string? sqlName = null;
        if (IsKeyword("as"))
        {
            _pos++; // 'as'
            if (Current.Kind is TokenKind.Identifier or TokenKind.String)
            {
                sqlName = Current.Text;
                _pos++;
            }
            else
            {
                Error("expected a constraint name after 'as'");
            }
        }

        Expect(TokenKind.Semicolon, "';' after the constraint");

        if (!TryMapConstraintKind(cname, out var kind))
        {
            _diagnostics.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.UnknownConstraint,
                    LocationOf(nameToken),
                    new EquatableArray<string>([cname])
                )
            );
            return;
        }

        constraints.Add(
            new ConstraintModel(
                kind,
                new EquatableArray<ConstraintArg>([.. args]),
                new EquatableArray<string>([.. targets]),
                new EquatableArray<CheckToken>([.. checkTokens]),
                sqlName,
                LocationOf(nameToken)
            )
        );
    }

    // annotation_stmt := 'annotation' name [ '(' args ')' ] ';'
    private void ParseAnnotationStatement(List<AnnotationModel> annotations)
    {
        _pos++; // 'annotation'
        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected an annotation name after 'annotation'");
            RecoverToStatementEnd();
            return;
        }

        var nameToken = Current;
        var aname = Current.Text;
        _pos++;

        var args = new List<ConstraintArg>();
        if (Current.Kind == TokenKind.LeftParen)
        {
            ParseArgList(args);
        }

        Expect(TokenKind.Semicolon, "';' after the annotation");

        annotations.Add(
            new AnnotationModel(
                aname,
                new EquatableArray<ConstraintArg>([.. args]),
                LocationOf(nameToken)
            )
        );
    }

    // arg_list := '(' arg (',' arg)* ')' ;  arg := literal | name '=' literal
    private void ParseArgList(List<ConstraintArg> args)
    {
        Expect(TokenKind.LeftParen, "'(' to open the argument list");
        while (Current.Kind != TokenKind.RightParen && Current.Kind != TokenKind.EndOfFile)
        {
            string? argName = null;
            if (Current.Kind == TokenKind.Identifier && Peek().Kind == TokenKind.Equals)
            {
                argName = Current.Text;
                _pos += 2; // name '='
            }

            var isNegative =
                Current.Kind == TokenKind.Unknown && Current.Text == "-" && Peek().IsNumber;

            if (isNegative)
            {
                _pos++; // '-'
                args.Add(new ConstraintArg(argName, "-" + Current.Text));
                _pos++;
            }
            else if (Current.IsNumber || Current.Kind is TokenKind.String or TokenKind.Identifier)
            {
                args.Add(
                    new ConstraintArg(argName, Current.Text, Current.Kind == TokenKind.String)
                );
                _pos++;
            }
            else
            {
                Error("expected an argument value");
                break;
            }

            if (Current.Kind == TokenKind.Comma)
            {
                _pos++;
            }
            else
            {
                break;
            }
        }

        Expect(TokenKind.RightParen, "')' to close the argument list");
    }

    // on_targets := '(' member (',' member)* ')'
    private void ParseOnTargets(List<string> targets)
    {
        Expect(TokenKind.LeftParen, "'(' after 'on'");
        while (Current.Kind != TokenKind.RightParen && Current.Kind != TokenKind.EndOfFile)
        {
            if (Current.Kind == TokenKind.Identifier)
            {
                targets.Add(Current.Text);
                _pos++;
            }
            else
            {
                Error("expected a member name in 'on (…)'");
                break;
            }

            if (Current.Kind == TokenKind.Comma)
            {
                _pos++;
            }
            else
            {
                break;
            }
        }

        Expect(TokenKind.RightParen, "')' to close 'on (…)'");
    }

    // Captures a parenthesized boolean expression for `constraint check (…)` as classified tokens.
    // Operators are mapped to their SQL spelling here (no convention needed); identifiers are resolved
    // to columns at emit time. No relationship navigation: a '.' is rejected.
    private void ParseCheckTokens(List<CheckToken> tokens)
    {
        Expect(TokenKind.LeftParen, "'(' after 'check'");
        var depth = 1;
        while (depth > 0 && Current.Kind != TokenKind.EndOfFile)
        {
            if (Current.Kind == TokenKind.LeftParen)
            {
                depth++;
                tokens.Add(new CheckToken(CheckTokenKind.LParen, "("));
                _pos++;
                continue;
            }

            if (Current.Kind == TokenKind.RightParen)
            {
                depth--;
                if (depth == 0)
                {
                    break;
                }

                tokens.Add(new CheckToken(CheckTokenKind.RParen, ")"));
                _pos++;
                continue;
            }

            switch (Current.Kind)
            {
                case TokenKind.Identifier:
                    tokens.Add(new CheckToken(CheckTokenKind.Identifier, Current.Text));
                    break;
                case TokenKind.Number or TokenKind.MalformedNumber:
                    tokens.Add(new CheckToken(CheckTokenKind.Number, Current.Text));
                    break;
                case TokenKind.String:
                    tokens.Add(new CheckToken(CheckTokenKind.String, Current.Text));
                    break;
                case TokenKind.Dot:
                    Error("relationship navigation is not allowed in a check expression");
                    break;
                default:
                    tokens.Add(new CheckToken(CheckTokenKind.Operator, MapCheckOperator(Current)));
                    break;
            }

            _pos++;
        }

        Expect(TokenKind.RightParen, "')' to close the check expression");
    }

    private static string MapCheckOperator(Token token) =>
        token.Kind switch
        {
            TokenKind.EqualEqual => "=",
            TokenKind.Equals => "=",
            TokenKind.BangEqual => "<>",
            TokenKind.AmpAmp => "AND",
            TokenKind.PipePipe => "OR",
            TokenKind.Bang => "NOT",
            _ => token.Text, // <=, >=, <, > carry through unchanged
        };

    private static bool TryMapConstraintKind(string name, out ConstraintKind kind)
    {
        switch (name)
        {
            case "primary":
                kind = ConstraintKind.Primary;
                return true;
            case "concurrency":
                kind = ConstraintKind.Concurrency;
                return true;
            case "unique":
                kind = ConstraintKind.Unique;
                return true;
            case "check":
                kind = ConstraintKind.Check;
                return true;
            case "one_of":
                kind = ConstraintKind.OneOf;
                return true;
            case "max":
                kind = ConstraintKind.Max;
                return true;
            case "min":
                kind = ConstraintKind.Min;
                return true;
            case "max_exclusive":
                kind = ConstraintKind.MaxExclusive;
                return true;
            case "min_exclusive":
                kind = ConstraintKind.MinExclusive;
                return true;
            case "max_length":
                kind = ConstraintKind.MaxLength;
                return true;
            case "min_length":
                kind = ConstraintKind.MinLength;
                return true;
            case "length":
                kind = ConstraintKind.Length;
                return true;
            case "range":
                kind = ConstraintKind.Range;
                return true;
            case "regex":
                kind = ConstraintKind.Regex;
                return true;
            default:
                kind = ConstraintKind.Unique;
                return false;
        }
    }

    private void RecoverToStatementEnd()
    {
        while (
            Current.Kind is not (TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.EndOfFile)
        )
        {
            _pos++;
        }

        if (Current.Kind == TokenKind.Semicolon)
        {
            _pos++;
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

    private Token Peek() => _tokens[System.Math.Min(_pos + 1, _tokens.Count - 1)];

    private void RecoverToMemberEnd()
    {
        while (
            Current.Kind is not (TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.EndOfFile)
        )
        {
            _pos++;
        }

        if (Current.Kind == TokenKind.Semicolon)
        {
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

    private void Error(string message) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.SyntaxError,
                LocationOf(Current),
                new EquatableArray<string>([message])
            )
        );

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
