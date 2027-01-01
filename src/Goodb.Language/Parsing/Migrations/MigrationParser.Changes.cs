using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Composition;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Parsing.Migrations;

// What the block of 'alter entity' and the body of a member hold.
internal sealed partial class MigrationParser
{
    private const string Removals =
        "unique(members), primary(members), check(name: \"…\"), index(name: \"…\"), postgres::no_overlap(name: \"…\"), policy(…), @table or 'constraint \"…\"' after 'remove'";

    private List<MemberChange> ReadChanges(string entity)
    {
        var changes = new List<MemberChange>();

        while (true)
        {
            if (
                _tokens.StartsNewLine
                && MigrationStatementBoundary.StartsExclusiveTopLevel(
                    _tokens.Tokens,
                    _tokens.Position
                )
            )
            {
                return changes;
            }

            if (_tokens.Current.Kind == TokenKind.Comma)
            {
                _tokens.Report(ItemEnd.Comma(_tokens.FilePath, _tokens.Current));
                _tokens.Advance();

                continue;
            }

            var annotations = AnnotationReader.ReadInFront(_tokens, isInChange: true);
            RefuseDangling(annotations);

            if (_tokens.Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                return changes;
            }

            if (ReadChange(entity) is { } change)
            {
                changes.Add(change);
            }
        }
    }

    // Consumes one token at least.
    private MemberChange? ReadChange(string entity)
    {
        var keyword = _tokens.Current;
        var location = _tokens.LocationOf(keyword);

        switch (keyword.Kind == TokenKind.Identifier ? keyword.Text : null)
        {
            case "add":
                _tokens.Advance();

                return ReadAddition(entity, location);
            case "adopt":
                _tokens.Advance();

                return ReadAdoption(entity, location);
            case "alter":
                _tokens.Advance();

                return ReadAnnotatedMember(entity) is { } altered
                    ? new AlterMember(altered, location)
                    : null;
            case "restore":
                _tokens.Advance();

                return ReadAnnotatedMember(entity) is { } restored
                    ? new RestoreMember(restored, location)
                    : null;
            case "rename":
                _tokens.Advance();

                return ReadRenamedMember(location);
            case "keep":
                _tokens.Advance();

                return ReadEndingName() is { } kept ? new KeepMember(kept, location) : null;
            case "drop":
                _tokens.Advance();

                return ReadEndingName() is { } dropped ? new DropMember(dropped, location) : null;
            case "remove":
                _tokens.Advance();

                return ReadRemoval(entity, location);
            default:
                Expected(
                    "'add', 'adopt', 'alter', 'restore', 'rename', 'keep', 'drop' or 'remove'"
                );
                SkipUnexpectedStatement();

                return null;
        }
    }

    // 'adopt' takes an index, a rule of periods (108) or a kept column (116), written as after 'add'.
    private MemberChange? ReadAdoption(string entity, LocationInfo location)
    {
        const string taken =
            "an index after 'adopt': 'index(…)', 'postgres::index(…)' or 'unique(…, where: …)', or 'postgres::no_overlap(…)', or a member that the database keeps: 'name: Type @stored(…)'";

        if (
            _tokens.Current.Kind != TokenKind.Identifier
            && !AnnotationReader.StartsAnnotation(_tokens.Current)
        )
        {
            Expected(taken);
            SkipRestOfBlock();

            return null;
        }

        var start = _tokens.LocationOf(_tokens.Current);

        switch (ReadAddition(entity, location, verb: "adopt"))
        {
            case AddIndex index:
                return index with { IsAdopted = true };
            case AddMember { Member.Parsed: ValueMember { Property.Kept: not null } } member:
                return member with { IsAdopted = true };
            case null:
                return null;
            default:
                _tokens.Report(
                    DiagnosticDescriptors.MigrationSyntaxError,
                    start,
                    $"'adopt' in 'alter entity' takes {taken}"
                );

                return null;
        }
    }

    // 'add' takes a member or an unprefixed entity rule (or an old '@'-prefixed rule, reported as ORM105).
    private MemberChange? ReadAddition(string entity, LocationInfo location, string verb = "add")
    {
        var start = _tokens.Position;
        var annotations = AnnotationReader.ReadInFront(_tokens, isInChange: true);

        if (
            annotations.Count == 0
            && _tokens.IsKeyword("foreign")
            && _tokens.Peek.Kind == TokenKind.Identifier
            && _tokens.Peek.Text == "key"
        )
        {
            _tokens.Report(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                _tokens.LocationOf(_tokens.Current),
                $"'{verb} foreign key'",
                "a reference member with 'by (…)' instead"
            );

            _tokens.Advance();
            SkipRestOfBlock();

            return null;
        }

        if (
            annotations.Count == 0
            && _tokens.Current.Kind == TokenKind.Identifier
            && (
                _tokens.Peek.Kind is TokenKind.DoubleColon or TokenKind.LeftParen
                || (
                    RuleNaming.IsEntityRule(_tokens.Current.Text)
                    && _tokens.Peek.Kind != TokenKind.Colon
                )
            )
        )
        {
            if (AnnotationReader.ReadRule(_tokens) is not { } rule)
            {
                SkipRestOfBlock();

                return null;
            }

            return ReadEntityRuleAddition(entity, rule, location);
        }

        // A member has ':' after its name, annotations in front of its name, or a malformed identifier that is no rule.
        if (_tokens.Current.Kind == TokenKind.Identifier)
        {
            return ReadMember(entity, annotations) is { } member
                ? new AddMember(member, location)
                : null;
        }

        // One that is read and not returned is reported already.
        if (annotations.Count == 0 && _tokens.Position > start)
        {
            SkipRestOfBlock();

            return null;
        }

        if (annotations.Count != 1)
        {
            Expected(
                "a member, or one of 'primary(…)', 'unique(…)', 'check(…)', 'index(…)', 'postgres::no_overlap(…)' and "
                    + "'policy(…)', after 'add'"
            );
            SkipRestOfBlock();

            return null;
        }

        var old = annotations[0];
        ReportRemovedRulePrefix(old, verb);

        return ReadEntityRuleAddition(entity, old, location);
    }

    private MemberChange? ReadEntityRuleAddition(
        string entity,
        Annotation rule,
        LocationInfo location
    )
    {
        if (rule.Name is AnnotationCatalog.Table or AnnotationCatalog.Schema)
        {
            _tokens.Report(
                DiagnosticDescriptors.MigrationSyntaxError,
                rule.Location,
                "'@table' is not added: it goes before 'alter entity'"
            );

            ExpectEndInBlock();

            return null;
        }

        var declared = DeclarationAnnotations.Read(
            _tokens,
            [rule],
            new AnnotationTarget(DeclarationKind.Entity, entity) { IsRuleBlock = true }
        );

        ExpectEndInBlock();

        if (declared.Policies.Count == 1)
        {
            return new AddPolicy(declared.Policies[0], location);
        }

        if (declared.Indexes.Count == 1)
        {
            return new AddIndex(declared.Indexes[0], location);
        }

        return declared.Constraints.Count == 1
            ? new AddEntityAnnotation(declared.Constraints[0], location)
            : null;
    }

    private MigrationMember? ReadAnnotatedMember(string entity) =>
        ReadMember(entity, AnnotationReader.Read(_tokens));

    // member := Name ":" Type ["?"] annotations ["=" value] ";"
    // Those in `annotations` stood in front of the name.
    private MigrationMember? ReadMember(string entity, IReadOnlyList<Annotation> annotations)
    {
        if (_tokens.Current.Kind != TokenKind.Identifier)
        {
            Expected("a member");
            SkipUnexpectedStatement();

            return null;
        }

        if (_members.ReadName() is not { } name)
        {
            SkipRestOfBlock();

            return null;
        }

        if (_members.StartsCollection(out _))
        {
            return ReadValueCollection(entity, name, annotations);
        }

        if (_members.ReadType(name, entity) is not { } signature)
        {
            SkipRestOfBlock();

            return null;
        }

        var type = _tokens.TextFrom(signature.Type);
        var after = AnnotationReader.ReadForMember(_tokens);
        var hasFill = _tokens.Accept(TokenKind.Equals);
        var valueStart = _tokens.Current;
        var fill = hasFill ? ReadFill() : null;

        if (hasFill && fill is null)
        {
            SkipRestOfBlock();

            return null;
        }

        var value = hasFill ? $" = {_tokens.TextFrom(valueStart)}" : string.Empty;
        after.AddRange(ReadAnnotationsAfterValue());
        ExpectEndInBlock();

        var declared = new LineAnnotations(annotations, after);
        declared.ReportOldPlace(_tokens, "a member", x => $"{name.Text}: {type}{x}{value}");

        var target = new AnnotationTarget(DeclarationKind.Member, name.Text, entity)
        {
            RepeatsConstraints = true,
        };

        var member = _members.Declare(signature, declared.All, new RemovedBlock([]), target);

        if (hasFill && member is ValueMember { Property.Kept: not null })
        {
            _tokens.Report(
                DiagnosticDescriptors.MigrationSyntaxError,
                _tokens.LocationOf(valueStart),
                $"the database computes '{name.Text}' for the rows that exist, so it takes no '= …'"
            );

            return null;
        }

        return member is null ? null : new MigrationMember(member, fill);
    }

    // A collection of values is a column (037). The rows that exist take the empty one, so it says no fill.
    private MigrationMember? ReadValueCollection(
        string entity,
        Token name,
        IReadOnlyList<Annotation> annotations
    )
    {
        var fields = new List<MigrationMember>();

        if (_collections.Read(name, () => ReadRecordFields(entity, fields)) is not { } member)
        {
            SkipRestOfBlock();

            return null;
        }

        if (_tables.IsOfTable(member.Reference))
        {
            var collection = WithItems(
                entity,
                _tables.Declare(member, annotations, entity),
                fields
            );
            ExpectEndInBlock();

            return collection is null
                ? null
                : new MigrationMember(new TableCollectionMember(collection), null);
        }

        if (!_values.IsOfValues(member.Reference))
        {
            _tokens.Report(
                DiagnosticDescriptors.SyntaxError,
                _tokens.LocationOf(member.First),
                "a collection of entities has no column, and is not written in a migration"
            );
            SkipRestOfBlock();

            return null;
        }

        var declared = _values.Declare(member, annotations, entity);
        ExpectEndInBlock();

        return declared is null ? null : new MigrationMember(declared, null);
    }

    // record := 'record' '{' member* '}', written where the element of a collection stands (048)
    private void ReadRecordFields(string entity, List<MigrationMember> fields)
    {
        if (!_tokens.Expect(TokenKind.LeftBrace, "'{' to open the record"))
        {
            return;
        }

        while (_tokens.Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile))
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

            if (ReadAnnotatedMember(entity) is not { } field)
            {
                return;
            }

            fields.Add(field);
        }

        _tokens.Expect(TokenKind.RightBrace, "'}' to close the record");
    }

    private TableCollectionModel? WithItems(
        string entity,
        TableCollectionModel? collection,
        List<MigrationMember> fields
    )
    {
        if (collection is null || !RecordWord.Is(collection.Element))
        {
            return collection;
        }

        var members = new EntityMembers();

        foreach (var field in fields)
        {
            members.Indexes.AddRange(field.Parsed.Indexes);

            switch (field.Parsed)
            {
                case ValueMember value:
                    members.Properties.Add(value.Property);
                    break;
                case ReferenceMember reference:
                    members.References.Add(reference.Reference);
                    break;
                case TableCollectionMember nested:
                    members.Collections.Add(nested.Collection);
                    break;
            }
        }

        var rules = new RecordReader(_tokens);

        return rules.Holding(
            entity,
            collection,
            rules.Declare(RecordWord.Record, collection.ElementLocation, members)
        );
    }

    // The value is of the statement and not of the member, so it comes last (038).
    private List<Annotation> ReadAnnotationsAfterValue()
    {
        var annotations = AnnotationReader.Read(_tokens);

        if (annotations.Count > 0)
        {
            _tokens.Report(
                DiagnosticDescriptors.MigrationSyntaxError,
                annotations[0].Location,
                "the annotations of a member go before its '= value'"
            );
        }

        return annotations;
    }

    // value := literal | "now()" | "todo"
    private ExistingRowsFill? ReadFill()
    {
        var first = _tokens.Current;

        if (_tokens.IsKeyword("todo"))
        {
            _tokens.Advance();

            return new UndecidedFill(_tokens.LocationOf(first));
        }

        if (AnnotationReader.StartsLibraryCall(_tokens))
        {
            return Given(AnnotationReader.ReadCall(_tokens, null), first);
        }

        if (StartsClock())
        {
            return Given(SchemaCallReader.Read(_tokens, null, isOfAnIndex: false), first);
        }

        if (!StartsLiteral())
        {
            Expected("a literal, 'now()' or 'todo' after '='");

            return null;
        }

        return Given(AnnotationReader.ReadValue(_tokens, null), first);
    }

    private GivenFill? Given(AnnotationArgument? value, Token first) =>
        value is null
            ? null
            : new GivenFill(
                DeclarationAnnotations.DefaultOf(value, LocationBetween(first, _tokens.Previous))
            );

    // Of a function of the module of that name the replay tells, which knows them.
    private bool StartsClock() =>
        (
            _tokens.Current is { Kind: TokenKind.Identifier, Text: "now" }
            && _tokens.Peek.Kind == TokenKind.LeftParen
        )
        || (
            _tokens.Current is { Kind: TokenKind.Identifier, Text: LanguageFunctions.Library }
            && _tokens.Peek.Kind == TokenKind.Dot
        );

    private bool StartsLiteral() =>
        _tokens.Current.IsNumber
        || _tokens.Current.Kind == TokenKind.String
        || (_tokens.Current.Kind == TokenKind.Minus && _tokens.Peek.IsNumber)
        || _tokens.IsKeyword("true")
        || _tokens.IsKeyword("false");

    private RenameMember? ReadRenamedMember(LocationInfo location)
    {
        if (ReadMemberName() is not { } from)
        {
            return null;
        }

        if (!ReadTo())
        {
            SkipRestOfBlock();

            return null;
        }

        if (ReadMemberName() is not { } to)
        {
            return null;
        }

        ExpectEndInBlock();

        return new RenameMember(from, to, location);
    }

    private MemberName? ReadEndingName()
    {
        var name = ReadMemberName();

        if (name is not null)
        {
            ExpectEndInBlock();
        }

        return name;
    }

    private MemberName? ReadMemberName()
    {
        if (_tokens.Current.Kind != TokenKind.Identifier || (_tokens.StartsNewLine && StartsNext()))
        {
            Expected("a member name");
            SkipRestOfBlock();

            return null;
        }

        var name = _tokens.Advance();

        return new MemberName(name.Text, _tokens.LocationOf(name));
    }

    private MemberChange? ReadRemoval(string entity, LocationInfo location)
    {
        if (
            _tokens.IsKeyword("foreign")
            && _tokens.Peek.Kind == TokenKind.Identifier
            && _tokens.Peek.Text == "key"
        )
        {
            _tokens.Report(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                _tokens.LocationOf(_tokens.Current),
                "'remove foreign key'",
                "a reference member with 'by (…)' instead"
            );

            _tokens.Advance();
            SkipRestOfBlock();

            return null;
        }

        if (_tokens.IsKeyword("constraint"))
        {
            _tokens.Advance();

            return ReadRemovedConstraint(location);
        }

        if (ReadRemovalTarget() is not { } target)
        {
            return null;
        }

        if (target is { Name: AnnotationCatalog.Policy, IsMalformed: false })
        {
            return ReadRemovedPolicy(entity, [target], location);
        }

        var removal = target.IsMalformed ? null : RemovalOf(target, location);

        if (removal is null && !target.IsMalformed)
        {
            _tokens.Report(
                DiagnosticDescriptors.MigrationSyntaxError,
                target.Location,
                $"expected {Removals} but found '{target.Text}'"
            );
        }

        ExpectEndInBlock();

        return removal;
    }

    // The rule as it was declared, since a policy has no name of its own to be removed by.
    private RemovePolicy? ReadRemovedPolicy(
        string entity,
        IReadOnlyList<Annotation> annotations,
        LocationInfo location
    )
    {
        var declared = DeclarationAnnotations.Read(
            _tokens,
            annotations,
            new AnnotationTarget(DeclarationKind.Entity, entity) { IsRuleBlock = true }
        );

        ExpectEndInBlock();

        return declared.Policies.Count == 1
            ? new RemovePolicy(declared.Policies[0], location)
            : null;
    }

    private RemoveConstraintByName? ReadRemovedConstraint(LocationInfo location)
    {
        if (_tokens.Current.Kind != TokenKind.String || _tokens.Current.Text.Length == 0)
        {
            Expected("the name of a constraint in quotes");
            SkipRestOfBlock();

            return null;
        }

        var name = TextLiteral.DecodeSchema(_tokens.Advance().Text);
        ExpectEndInBlock();

        return new RemoveConstraintByName(name, location);
    }

    private Annotation? ReadRemovalTarget()
    {
        if (_tokens.Current.Kind == TokenKind.Identifier)
        {
            if (AnnotationReader.ReadRule(_tokens) is { } rule)
            {
                return rule;
            }

            SkipRestOfBlock();

            return null;
        }

        var start = _tokens.Position;
        var annotations = AnnotationReader.ReadInFront(_tokens, isInChange: true);

        // One that is read and not returned is reported already.
        if (annotations.Count == 0 && _tokens.Position > start)
        {
            SkipRestOfBlock();

            return null;
        }

        if (annotations.Count != 1)
        {
            Expected(Removals);
            SkipRestOfBlock();

            return null;
        }

        var target = annotations[0];
        ReportRemovedRulePrefix(target, "remove");

        return target;
    }

    private void ReportRemovedRulePrefix(Annotation annotation, string verb)
    {
        if (annotation.IsMalformed || !RuleNaming.IsEntityRule(annotation.Name))
        {
            return;
        }

        _tokens.Report(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            annotation.Location,
            $"'{verb} {annotation.Text}'",
            $"'{verb} {EntityRulePlacement.AsRuleStatement(annotation)}'"
        );
    }

    // removal := "unique" "(" identifier {"," identifier} ["," "name" ":" String] ")"
    //          | "primary" "(" identifier {"," identifier} ")"
    //          | ("check" | "index" | "postgres::no_overlap") "(" "name" ":" String ")" | "@table"
    private static MemberChange? RemovalOf(Annotation annotation, LocationInfo location)
    {
        var written = annotation.Arguments.TakeWhile(x => x.Name is null).ToList();
        var named = annotation.Arguments.Skip(written.Count).ToList();

        var isWellFormed =
            !annotation.EndsInComma
            && written.All(x => x.Kind == TokenKind.Identifier)
            && named.Count <= 1
            && named.All(x => x is { Name: "name", Kind: TokenKind.String, Value.Length: > 0 });

        if (!isWellFormed)
        {
            return null;
        }

        var name = named.Count == 0 ? null : TextLiteral.DecodeSchema(named[0].Value);

        var members = new EquatableArray<MemberName>([
            .. written.Select(x => new MemberName(x.Value, x.Location!)),
        ]);

        return annotation.Name switch
        {
            // One with a condition is an index (063), and so is one with an expression (101, 106), which its name removes.
            "unique"
                when members.Count > 0
                    && annotation is { IsConditional: false, HasExpression: false } =>
                new RemoveUnique(members, name, location),
            "primary" when members.Count > 0 && name is null => new RemovePrimary(
                members,
                location
            ),
            "check"
                when annotation is { Check: null, Sql: null }
                    && members.Count == 0
                    && name is not null => new RemoveCheck(name, annotation.Database, location),
            AnnotationCatalog.Index
                when annotation is { Check: null, Sql: null }
                    && members.Count == 0
                    && name is not null => new RemoveIndex(name, location),
            AnnotationCatalog.NoOverlap
                when annotation is { Check: null, Sql: null, Database: not null }
                    && members.Count == 0
                    && name is not null => new RemoveIndex(name, location) { IsNoOverlap = true },
            AnnotationCatalog.Table when !annotation.IsRule && annotation.Arguments.Count == 0 =>
                new RemoveTable(location),
            _ => null,
        };
    }
}
