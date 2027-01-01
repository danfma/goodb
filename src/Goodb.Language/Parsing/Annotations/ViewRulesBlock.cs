using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// The <c>rules</c> of a materialized view (099), which stand after its query: a key and indexes, each of which is an
/// index of the database. The query is the <see cref="UnitParser"/>'s, which passes over them.
/// </summary>
internal static class ViewRulesBlock
{
    /// <summary>Reads past the body of a view, and gives the indexes that its <c>rules</c> declare.</summary>
    /// <param name="tokens">The tokens, which stand at the '{' of the view.</param>
    /// <param name="view">The name of the view.</param>
    /// <param name="isMaterialized">Whether it takes rules; those of another view are the UnitParser's to refuse.</param>
    public static EquatableArray<IndexModel> ReadPast(
        TokenStream tokens,
        string view,
        bool isMaterialized
    )
    {
        var rules = new List<Annotation>();
        var hasRules = false;
        var depth = 0;

        while (!tokens.IsAtEnd)
        {
            if (isMaterialized && depth == 1 && StartsRules(tokens))
            {
                EntityRulePlacement.ReadRulesBlock(tokens, view, hasRules, rules);
                hasRules = true;

                continue;
            }

            var kind = tokens.Advance().Kind;

            if (kind == TokenKind.LeftBrace)
            {
                depth++;
            }
            else if (kind == TokenKind.RightBrace && --depth <= 0)
            {
                break;
            }
        }

        return IndexesOf(tokens, view, rules);
    }

    /// <summary>Whether the rule is one that a table has and a materialized view has not.</summary>
    public static bool IsOfATableAlone(string rule) =>
        rule is AnnotationCatalog.Policy or AnnotationCatalog.NoOverlap
        || AnnotationCatalog.Find(rule)?.Constraint == ConstraintKind.Check;

    // After the '}' of a 'select', so that 'select rules { … }' of a row of that name is a projection.
    private static bool StartsRules(TokenStream tokens) =>
        tokens.Previous.Kind is TokenKind.RightBrace or TokenKind.Semicolon
        && EntityRulePlacement.StartsRulesBlock(tokens);

    private static EquatableArray<IndexModel> IndexesOf(
        TokenStream tokens,
        string view,
        List<Annotation> rules
    )
    {
        MemberNamesInAnnotations.Say(tokens.Said, rules, view, isOfEntity: true);
        var refused = rules.Where(x => IsOfATableAlone(x.Name)).ToList();

        foreach (var rule in refused)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidView,
                rule.Location,
                $"'{rule.Name}' is no rule of a materialized view, which takes 'primary', 'unique' and 'index'"
            );
        }

        // They name members, as those of an entity do.
        var declared = DeclarationAnnotations.Read(
            tokens,
            [.. rules.Except(refused)],
            new AnnotationTarget(DeclarationKind.Entity, view)
            {
                IsRuleBlock = true,
                IsOfAView = true,
            }
        );

        return new EquatableArray<IndexModel>([
            .. declared.Constraints.Select(AsIndex),
            .. declared.Indexes,
        ]);
    }

    // PostgreSQL has no constraint of a materialized view, and a unique index says the same.
    private static IndexModel AsIndex(ConstraintModel key) =>
        new(
            new EquatableArray<IndexMember>([
                .. key.Targets.Select(x => new IndexMember(x, Descending: false, key.Location)),
            ]),
            IsUnique: true,
            Where: null,
            key.SqlName,
            key.Location
        )
        {
            IsPrimary = key.Kind == ConstraintKind.Primary,
            IsAcrossTenants = key.IsAcrossTenants,
            IsNamedAsRule = key.IsNamedAsRule,
        };
}
