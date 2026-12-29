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

        while (tokens.Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile))
        {
            if (tokens.IsAtCursor)
            {
                hadErrorOrCursor = true;

                if (AnnotationReader.ReadRule(tokens) is { } asked)
                {
                    rules.Add(asked);
                }

                continue;
            }

            if (AnnotationReader.StartsAnnotation(tokens.Current))
            {
                var prefixed = AnnotationReader.Read(tokens);

                if (prefixed.Count == 0)
                {
                    hadErrorOrCursor = true;
                    tokens.SkipStatement();

                    continue;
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

                if (!tokens.Accept(TokenKind.Semicolon))
                {
                    tokens.Expect(TokenKind.Semicolon, "';' after the rule");
                }

                continue;
            }

            if (tokens.Current.Kind == TokenKind.Identifier)
            {
                var read = AnnotationReader.ReadRule(tokens);

                if (read is null)
                {
                    hadErrorOrCursor = true;
                    tokens.SkipStatement();

                    continue;
                }

                rules.Add(read);

                if (read.Cursor != AnnotationCursor.None)
                {
                    hadErrorOrCursor = true;
                    tokens.Accept(TokenKind.Semicolon);
                }
                else if (!tokens.Expect(TokenKind.Semicolon, "';' after the rule"))
                {
                    hadErrorOrCursor = true;
                    tokens.SkipStatement();
                }

                continue;
            }

            hadErrorOrCursor = true;
            tokens.Error($"unexpected '{TokenStream.Describe(tokens.Current)}' in 'rules' block");
            tokens.SkipStatement();
        }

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
                !x.IsRule
                && !x.IsMalformed
                && !RemovedAnnotationNames.Is(x.Name)
                && IsEntityRule(x.Name)
            )
            .ToList();

        if (misplaced.Count == 0)
        {
            return;
        }

        var suggested = string.Join(" ", misplaced.Select(AsRuleStatement));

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
            target.IsRecordMember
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
    /// written on that member instead (Point 7).
    /// </summary>
    public static void RefuseSingleOwnMemberRules(
        TokenStream tokens,
        string entity,
        IReadOnlyList<Annotation> rules,
        IReadOnlyList<PropertyModel> ownProperties,
        IReadOnlyList<ReferenceModel> ownReferences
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
                MemberSuggestionOf(rule, ownScalars, ownValueCollections, ownToOneRefs) is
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

    /// <summary>Rewrites an annotation such as <c>@unique(a, b)</c> into a rule statement <c>unique(a, b);</c>.</summary>
    public static string AsRuleStatement(Annotation annotation) => WithoutAt(annotation.Text) + ";";

    /// <summary>Rewrites a member annotation such as <c>@unique(where: x)</c> into <c>unique(member, where: x);</c>.</summary>
    public static string AsRuleWithMember(Annotation annotation, string member)
    {
        var text = WithoutAt(annotation.Text);
        var open = text.IndexOf('(');

        return open < 0
            ? $"{text}({member});"
            : $"{text.Substring(0, open + 1)}{member}, {text.Substring(open + 1)};";
    }

    private static string WithoutAt(string text) =>
        text.StartsWith("@", System.StringComparison.Ordinal) ? text.Substring(1) : text;

    private static (string Member, string Annotation)? MemberSuggestionOf(
        Annotation rule,
        HashSet<string> ownScalars,
        HashSet<string> ownValueCollections,
        HashSet<string> ownToOneRefs
    )
    {
        var positional = rule.Arguments.Where(x => x.Name is null).ToList();

        if (rule.Name == "primary")
        {
            if (
                positional is [{ Kind: TokenKind.Identifier } one]
                && PartName.PartOf(one.Value) is null
                && ownScalars.Contains(one.Value)
            )
            {
                return (one.Value, MemberAnnotationWithoutTargets(rule));
            }

            return null;
        }

        if (rule.Name == AnnotationCatalog.Unique)
        {
            if (
                !rule.IsConditional
                && positional is [{ Kind: TokenKind.Identifier } one]
                && PartName.PartOf(one.Value) is null
                && (ownScalars.Contains(one.Value) || ownToOneRefs.Contains(one.Value))
            )
            {
                return (one.Value, MemberAnnotationWithoutTargets(rule));
            }

            return null;
        }

        if (rule.Name == AnnotationCatalog.Index)
        {
            if (
                !rule.IsConditional
                && !rule.Arguments.Any(x => x.Name == AnnotationArguments.Include)
                && positional is [{ Kind: TokenKind.Identifier, IsDescending: false } one]
                && PartName.PartOf(one.Value) is null
                && (
                    ownScalars.Contains(one.Value)
                    || ownValueCollections.Contains(one.Value)
                    || ownToOneRefs.Contains(one.Value)
                )
            )
            {
                return (one.Value, MemberAnnotationWithoutTargets(rule));
            }

            return null;
        }

        if (rule.Name == "check")
        {
            if (rule.Sql is not null || rule.HasQuotedCondition || rule.Check is not { } expression)
            {
                return null;
            }

            var referenced = expression
                .DescendantsAndSelf()
                .OfType<NameExpression>()
                .Select(x => x.Segments[0].Text)
                .Distinct(System.StringComparer.Ordinal)
                .ToList();

            if (referenced.Count == 1 && ownScalars.Contains(referenced[0]))
            {
                return (referenced[0], "@" + WithoutAt(rule.Text));
            }
        }

        return null;
    }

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
