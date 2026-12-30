using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// Reads and judges entity-level rules inside <c>rules { … }</c>, reports annotations left before an entity (ORM105),
/// and enforces the single-place rule between members and <c>rules</c> (ORM620–ORM624) (085).
/// </summary>
internal static class EntityRulePlacement
{
    /// <summary>Whether the annotation name is one of the entity-level rules that belong in <c>rules { … }</c>.</summary>
    public static bool IsEntityRule(string name) =>
        name is "primary" or "unique" or "check" or "index" or "policy";

    /// <summary>Whether the annotation is a rule of an entity that is not written in <c>rules</c>.</summary>
    public static bool StandsOutsideRules(Annotation annotation) =>
        !annotation.IsRule && IsEntityRule(annotation.Name);

    /// <summary>
    /// Whether the user has to write <paramref name="name"/> without <c>@</c> where it is read: in <c>rules</c>, or
    /// as a rule of an entity that was left outside of it.
    /// </summary>
    public static bool IsNamedAsRule(TokenStream tokens, string name, bool isRule) =>
        isRule
        || tokens.IsInRulesBlock
        || (tokens.OldRuleSite != OldRuleSite.None && IsEntityRule(name));

    /// <summary>What stands before <paramref name="name"/> where it is read: <c>@</c>, or nothing for a rule.</summary>
    public static string PrefixOf(TokenStream tokens, string name, bool isRule) =>
        IsNamedAsRule(tokens, name, isRule) ? string.Empty : "@";

    /// <summary>The annotation or the rule as a message names it, such as <c>'check'</c> or <c>'@check'</c>.</summary>
    public static string Quoted(TokenStream tokens, string name, bool isRule) =>
        $"'{PrefixOf(tokens, name, isRule)}{name}'";

    /// <summary>The same of one that is read already, where no more than itself is known.</summary>
    public static string Quoted(Annotation annotation, string name) =>
        annotation.IsRule ? $"'{name}'" : $"'@{name}'";

    /// <summary>
    /// What the annotations that start here stand for, by what follows them. <paramref name="isInChange"/> says that
    /// they follow <c>add</c> or <c>remove</c>, where all but those of a member are rules.
    /// </summary>
    public static OldRuleSite SiteOfAnnotations(TokenStream tokens, bool isInChange)
    {
        if (!AnnotationReader.StartsAnnotation(tokens.Current))
        {
            return OldRuleSite.None;
        }

        var past = OffsetPastAnnotations(tokens);
        var next = tokens.PeekAt(past);

        if (isInChange)
        {
            var isMember =
                next.Kind == TokenKind.Identifier
                && tokens.PeekAt(past + 1).Kind == TokenKind.Colon;

            return isMember ? OldRuleSite.None : OldRuleSite.Change;
        }

        return SiteBefore(next);
    }

    /// <summary>Whether a <c>rules { … }</c> block starts at the current token (keeping <c>rules: Type;</c> free).</summary>
    public static bool StartsRulesBlock(TokenStream tokens) =>
        tokens.IsKeyword("rules") && tokens.Peek.Kind == TokenKind.LeftBrace;

    /// <summary>Reads a <c>rules { … }</c> block into <paramref name="rules"/>, reporting ORM621/ORM622/ORM105.</summary>
    public static void ReadRulesBlock(
        TokenStream tokens,
        string entity,
        bool isDuplicate,
        List<Annotation> rules
    )
    {
        var rulesToken = tokens.Advance(); // 'rules'
        tokens.Said?.Declare(rulesToken, NameKind.Rules);

        if (isDuplicate)
        {
            tokens.Report(
                DiagnosticDescriptors.DuplicateRulesBlock,
                tokens.LocationOf(rulesToken),
                entity
            );
        }

        if (!tokens.Expect(TokenKind.LeftBrace, "'{' to open the 'rules' block"))
        {
            return;
        }

        var countBefore = rules.Count;
        var hadErrorOrCursor = false;
        tokens.IsInRulesBlock = true;

        while (tokens.Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile))
        {
            if (tokens.StartsNewLine && tokens.StartsStatement())
            {
                break;
            }

            if (tokens.Current.Kind == TokenKind.Comma)
            {
                hadErrorOrCursor = true;
                tokens.Report(ItemEnd.Comma(tokens.FilePath, tokens.Current));
                tokens.Advance();

                continue;
            }

            if (tokens.IsAtCursor)
            {
                hadErrorOrCursor = true;
                ReadCursorRule(tokens, rules);

                continue;
            }

            if (AnnotationReader.StartsAnnotation(tokens.Current))
            {
                hadErrorOrCursor |= ReadPrefixedRuleInBlock(tokens, rules);

                continue;
            }

            if (tokens.Current.Kind == TokenKind.Identifier)
            {
                hadErrorOrCursor |= ReadUnprefixedRuleInBlock(tokens, rules);

                continue;
            }

            hadErrorOrCursor = true;
            tokens.Error($"unexpected '{TokenStream.Describe(tokens.Current)}' in 'rules' block");
            tokens.SkipLine();
        }

        tokens.IsInRulesBlock = false;

        if (rules.Count == countBefore && !hadErrorOrCursor)
        {
            tokens.Report(
                DiagnosticDescriptors.EmptyRulesBlock,
                tokens.LocationOf(rulesToken),
                entity
            );
        }

        tokens.Expect(TokenKind.RightBrace, "'}' to close the 'rules' block");
        tokens.Covered(rulesToken, rulesToken);
    }

    /// <summary>
    /// Reports ORM105 once when entity-level rule annotations stand before <c>entity</c>, <c>abstract entity</c>,
    /// <c>trait</c>, <c>create entity</c>, <c>adopt entity</c>, or <c>external entity</c>.
    /// </summary>
    public static void ReportOldEntityAnnotations(
        TokenStream tokens,
        IReadOnlyList<Annotation> annotations,
        string declaration
    )
    {
        var misplaced = annotations
            .Where(x =>
                !x.IsMalformed && !RemovedAnnotationNames.Is(x) && StandsOutsideRules(x)
            )
            .ToList();

        if (misplaced.Count == 0)
        {
            return;
        }

        var suggested = string.Join("; ", misplaced.Select(AsRuleStatement));

        tokens.Suggestions.Add(
            new RemovedFormSuggestion(
                misplaced[0].Location,
                tokens.SpanFrom(misplaced[0].Location.TextSpan.Start),
                []
            )
        );

        tokens.Report(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            misplaced[0].Location,
            $"an annotation before '{declaration}'",
            $"'rules {{ {suggested} }}' inside '{declaration}'"
        );
    }

    /// <summary>
    /// Reports ORM624 when a member annotation uses <c>where:</c> or <c>include:</c>, which belong only in
    /// <c>rules</c>. Returns <see langword="true"/> when reported.
    /// </summary>
    public static bool RefuseMemberOptionsInRules(
        TokenStream tokens,
        AnnotationDefinition definition,
        Annotation annotation,
        AnnotationTarget target
    )
    {
        if (
            target.IsInRecord
            || target.Kind
                is not (
                    DeclarationKind.Member
                    or DeclarationKind.Reference
                    or DeclarationKind.ValueCollection
                )
        )
        {
            return false;
        }

        var isUniqueWithWhere =
            definition.Name == AnnotationCatalog.Unique && annotation.IsConditional;

        var isIndexWithWhere =
            definition.Name == AnnotationCatalog.Index && annotation.IsConditional;

        var isIndexWithInclude =
            definition.Name == AnnotationCatalog.Index
            && annotation.Arguments.Any(x => x.Name == AnnotationArguments.Include);

        if (!isUniqueWithWhere && !isIndexWithWhere && !isIndexWithInclude)
        {
            return false;
        }

        var option =
            isIndexWithInclude && !isIndexWithWhere
                ? AnnotationArguments.Include
                : AnnotationArguments.Where;

        var entity = target.Entity ?? "…";
        var rule = AsRuleWithMember(annotation, target.Name);

        tokens.Report(
            DiagnosticDescriptors.MemberAnnotationBelongsInRules,
            annotation.Location,
            annotation.Text,
            entity,
            target.Name,
            option,
            rule
        );

        return true;
    }

    /// <summary>
    /// Reports ORM623 for every rule in <c>rules</c> that names one member declared by this entity itself and can be
    /// written on that member instead (Point 7). Pass <paramref name="allowUnnamedChecks"/> in migrations, where
    /// inherited members are flattened into <c>create</c>/<c>adopt</c>/<c>external entity</c> and an unnamed check
    /// keeps its derived <c>{table}_check</c> name only in <c>rules</c>.
    /// </summary>
    public static void RefuseSingleOwnMemberRules(
        TokenStream tokens,
        string entity,
        IReadOnlyList<Annotation> rules,
        IReadOnlyList<PropertyModel> ownProperties,
        IReadOnlyList<ReferenceModel> ownReferences,
        bool allowUnnamedChecks = false
    )
    {
        if (rules.Count == 0)
        {
            return;
        }

        var ownScalars = new HashSet<string>(
            ownProperties.Where(x => !x.IsValueCollection).Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        var ownValueCollections = new HashSet<string>(
            ownProperties.Where(x => x.IsValueCollection).Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        var ownToOneRefs = new HashSet<string>(
            ownReferences.Where(x => x.Kind == ReferenceKind.Ref).Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        var entityTarget = new AnnotationTarget(DeclarationKind.Entity, entity)
        {
            IsRuleBlock = true,
        };

        foreach (var rule in rules)
        {
            if (rule.IsMalformed || rule.Cursor != AnnotationCursor.None)
            {
                continue;
            }

            if (AnnotationCatalog.Find(rule.Name) is not { } definition)
            {
                continue;
            }

            if (
                AnnotationArguments.IsOfAnIndexOnAConstraint(definition, rule)
                || AnnotationArguments.Fault(definition, rule, entityTarget) is not null
            )
            {
                continue;
            }

            if (
                MemberSuggestionOf(
                    rule,
                    ownScalars,
                    ownValueCollections,
                    ownToOneRefs,
                    allowUnnamedChecks
                ) is
                { } suggestion
            )
            {
                tokens.Report(
                    DiagnosticDescriptors.RuleBelongsOnMember,
                    rule.Location,
                    rule.Text,
                    entity,
                    suggestion.Annotation,
                    suggestion.Member
                );
            }
        }
    }

    /// <summary>
    /// The single root member name referenced by a GoodbQL check expression, or <see langword="null"/> when the
    /// expression references zero or more than one distinct member.
    /// </summary>
    public static string? SingleReferencedMemberOf(Expression expression)
    {
        var referenced = expression
            .DescendantsAndSelf()
            .OfType<NameExpression>()
            .Select(x => x.Segments[0].Text)
            .Distinct(System.StringComparer.Ordinal)
            .ToList();

        return referenced.Count == 1 ? referenced[0] : null;
    }

    /// <summary>
    /// Whether an entity-level constraint is written on a single member of <paramref name="entity"/> when authoring a
    /// migration body (<c>create</c>/<c>adopt</c>/<c>external entity</c>): unnamed checks stay in <c>rules</c> to
    /// preserve their derived <c>{table}_check</c> name.
    /// </summary>
    public static bool IsWrittenOnMember(EntityModel entity, ConstraintModel constraint) =>
        MemberOfConstraint(entity, constraint) is not null;

    /// <summary>
    /// Whether an entity-level constraint belongs on the specific member <paramref name="memberName"/> of
    /// <paramref name="entity"/>.
    /// </summary>
    public static bool IsWrittenOnMember(
        EntityModel entity,
        ConstraintModel constraint,
        string memberName
    ) => MemberOfConstraint(entity, constraint) == memberName;

    /// <summary>
    /// Whether an index belongs on a single member of <paramref name="entity"/> rather than in <c>rules</c>
    /// (Point 7, shared by authoring and validation).
    /// </summary>
    public static bool IsIndexWrittenOnMember(EntityModel entity, IndexModel index) =>
        !index.IsUnique
        && index.Where is null
        && index.Sql is null
        && index.Include.Count == 0
        && index.Members is [{ Descending: false, Name: var name }]
        && PartName.PartOf(name) is null
        && (
            entity.Properties.Any(x => x.Name == name)
            || entity.References.Any(x => x.Name == name && x.Kind == ReferenceKind.Ref)
        );

    /// <summary>Rewrites an annotation such as <c>@unique(a, b)</c> into a rule statement <c>unique(a, b)</c>.</summary>
    public static string AsRuleStatement(Annotation annotation) =>
        ReplacementText.WithoutAt(annotation.Text);

    /// <summary>Rewrites a member annotation such as <c>@unique(where: x)</c> into <c>unique(member, where: x)</c>.</summary>
    public static string AsRuleWithMember(Annotation annotation, string member)
    {
        var text = ReplacementText.WithoutAt(annotation.Text);
        var open = text.IndexOf('(');

        return open < 0
            ? $"{text}({member})"
            : $"{text.Substring(0, open + 1)}{member}, {text.Substring(open + 1)}";
    }

    // What the word after the annotations says they stand in front of.
    private static OldRuleSite SiteBefore(Token next)
    {
        var word = next.Kind == TokenKind.Identifier ? next.Text : string.Empty;

        return word switch
        {
            "entity" or "abstract" or "trait" or "external" or "adopt" or "create" =>
                OldRuleSite.Declaration,
            "alter" => OldRuleSite.Change,
            _ => OldRuleSite.None,
        };
    }

    // How far the first token after the annotations is, each with its database and its parentheses.
    private static int OffsetPastAnnotations(TokenStream tokens)
    {
        var (from, past) = tokens.AnnotationsLookedPast;

        if (tokens.Position >= from && tokens.Position < past)
        {
            return past - tokens.Position;
        }

        var offset = 0;

        while (AnnotationReader.StartsAnnotation(tokens.PeekAt(offset)))
        {
            offset++;

            if (tokens.PeekAt(offset).Kind == TokenKind.DoubleColon)
            {
                offset += 2;
            }

            if (tokens.PeekAt(offset).Kind == TokenKind.LeftParen)
            {
                offset = OffsetPastParentheses(tokens, offset);
            }
        }

        tokens.AnnotationsLookedPast = (tokens.Position, tokens.Position + offset);

        return offset;
    }

    private static int OffsetPastParentheses(TokenStream tokens, int offset)
    {
        var depth = 0;

        do
        {
            var kind = tokens.PeekAt(offset).Kind;

            if (kind == TokenKind.EndOfFile)
            {
                return offset;
            }

            depth +=
                kind == TokenKind.LeftParen ? 1
                : kind == TokenKind.RightParen ? -1
                : 0;

            offset++;
        } while (depth > 0);

        return offset;
    }

    private static void ReadCursorRule(TokenStream tokens, List<Annotation> rules)
    {
        if (AnnotationReader.ReadRule(tokens) is { } asked)
        {
            rules.Add(asked);
        }
    }

    private static bool ReadPrefixedRuleInBlock(TokenStream tokens, List<Annotation> rules)
    {
        var prefixed = AnnotationReader.Read(tokens);

        if (prefixed.Count == 0)
        {
            tokens.SkipRestOfLine();

            return true;
        }

        foreach (var annotation in prefixed)
        {
            var asRule = AsRuleStatement(annotation);

            if (!annotation.IsMalformed)
            {
                tokens.Report(
                    DiagnosticDescriptors.RemovedDeclarationSyntax,
                    annotation.Location,
                    $"'{annotation.Text}' in 'rules'",
                    $"'{asRule}' without '@'"
                );
            }

            rules.Add(annotation with { IsRule = true });
        }

        tokens.EndsItem(inBlock: true, startsNext: () => StartsRuleInBlock(tokens));

        return false;
    }

    private static bool ReadUnprefixedRuleInBlock(TokenStream tokens, List<Annotation> rules)
    {
        if (
            tokens.IsKeyword("foreign")
            && tokens.Peek.Kind == TokenKind.Identifier
            && tokens.Peek.Text == "key"
        )
        {
            tokens.Report(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                tokens.LocationOf(tokens.Current),
                "'foreign key' in 'rules'",
                "a reference member with 'by (…)' instead"
            );

            tokens.SkipLine();

            return true;
        }

        var read = AnnotationReader.ReadRule(tokens);

        if (read is null)
        {
            tokens.SkipRestOfLine();

            return true;
        }

        rules.Add(read);

        if (read.Cursor != AnnotationCursor.None)
        {
            tokens.Accept(TokenKind.Semicolon);

            return true;
        }

        if (read.IsMalformed)
        {
            tokens.SkipRestOfLine();

            return true;
        }

        return !tokens.EndsItem(inBlock: true, startsNext: () => StartsRuleInBlock(tokens));
    }

    private static bool StartsRuleInBlock(TokenStream tokens) =>
        tokens.Current.Kind == TokenKind.Identifier
        || AnnotationReader.StartsAnnotation(tokens.Current);

    private static string? MemberOfConstraint(EntityModel entity, ConstraintModel constraint)
    {
        if (constraint.Kind == ConstraintKind.Primary)
        {
            return
                constraint.Targets is [var target]
                && PartName.PartOf(target) is null
                && entity.Properties.Any(x => x.Name == target && !x.IsValueCollection)
                ? target
                : null;
        }

        if (constraint.Kind == ConstraintKind.Unique)
        {
            return
                constraint.Targets is [var target]
                && PartName.PartOf(target) is null
                && (
                    entity.Properties.Any(x => x.Name == target && !x.IsValueCollection)
                    || entity.References.Any(x => x.Name == target && x.Kind == ReferenceKind.Ref)
                )
                ? target
                : null;
        }

        if (
            constraint.Kind == ConstraintKind.Check
            && constraint.Sql is null
            && constraint.SqlName is not null
            && constraint.Check is { } check
            && SingleReferencedMemberOf(check) is { } member
            && entity.Properties.Any(x => x.Name == member && !x.IsValueCollection)
        )
        {
            return member;
        }

        return null;
    }

    private static (string Member, string Annotation)? MemberSuggestionOf(
        Annotation rule,
        HashSet<string> ownScalars,
        HashSet<string> ownValueCollections,
        HashSet<string> ownToOneRefs,
        bool allowUnnamedChecks
    )
    {
        var positional = rule.Arguments.Where(x => x.Name is null).ToList();

        return rule.Name switch
        {
            "primary" => SinglePrimaryMember(rule, positional, ownScalars),
            AnnotationCatalog.Unique => SingleUniqueMember(
                rule,
                positional,
                ownScalars,
                ownToOneRefs
            ),
            AnnotationCatalog.Index => SingleIndexMember(
                rule,
                positional,
                ownScalars,
                ownValueCollections,
                ownToOneRefs
            ),
            "check" => SingleCheckMember(rule, ownScalars, allowUnnamedChecks),
            _ => null,
        };
    }

    private static (string Member, string Annotation)? SinglePrimaryMember(
        Annotation rule,
        List<AnnotationArgument> positional,
        HashSet<string> ownScalars
    ) =>
        positional is [{ Kind: TokenKind.Identifier } one]
        && PartName.PartOf(one.Value) is null
        && ownScalars.Contains(one.Value)
            ? (one.Value, MemberAnnotationWithoutTargets(rule))
            : null;

    private static (string Member, string Annotation)? SingleUniqueMember(
        Annotation rule,
        List<AnnotationArgument> positional,
        HashSet<string> ownScalars,
        HashSet<string> ownToOneRefs
    ) =>
        !rule.IsConditional
        && positional is [{ Kind: TokenKind.Identifier } one]
        && PartName.PartOf(one.Value) is null
        && (ownScalars.Contains(one.Value) || ownToOneRefs.Contains(one.Value))
            ? (one.Value, MemberAnnotationWithoutTargets(rule))
            : null;

    private static (string Member, string Annotation)? SingleIndexMember(
        Annotation rule,
        List<AnnotationArgument> positional,
        HashSet<string> ownScalars,
        HashSet<string> ownValueCollections,
        HashSet<string> ownToOneRefs
    ) =>
        !rule.IsConditional
        && !rule.Arguments.Any(x => x.Name == AnnotationArguments.Include)
        && positional is [{ Kind: TokenKind.Identifier, IsDescending: false } one]
        && PartName.PartOf(one.Value) is null
        && (
            ownScalars.Contains(one.Value)
            || ownValueCollections.Contains(one.Value)
            || ownToOneRefs.Contains(one.Value)
        )
            ? (one.Value, MemberAnnotationWithoutTargets(rule))
            : null;

    private static (string Member, string Annotation)? SingleCheckMember(
        Annotation rule,
        HashSet<string> ownScalars,
        bool allowUnnamedChecks
    ) =>
        rule.Sql is null
        && (!allowUnnamedChecks || rule.Arguments.Any(x => x.Name == AnnotationArguments.Name))
        && rule.Check is { } expression
        && SingleReferencedMemberOf(expression) is { } member
        && ownScalars.Contains(member)
            ? (member, "@" + ReplacementText.WithoutAt(rule.Text))
            : null;

    // Rebuilds '@[db::]name' or '@[db::]name(namedArgs)' without the positional member target.
    private static string MemberAnnotationWithoutTargets(Annotation rule)
    {
        var prefix = rule.Database is { } database ? $"{database.Value}::" : string.Empty;

        var named = rule
            .Arguments.Where(x => x.Name is not null)
            .Select(x =>
                x.Kind == TokenKind.String ? $"{x.Name}: \"{x.Value}\"" : $"{x.Name}: {x.Value}"
            )
            .ToList();

        return named.Count == 0
            ? $"@{prefix}{rule.Name}"
            : $"@{prefix}{rule.Name}({string.Join(", ", named)})";
    }
}
