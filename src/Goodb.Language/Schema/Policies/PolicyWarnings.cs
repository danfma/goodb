using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>
/// What a database checks without the policies (041): foreign keys and unique values. Each warning says where a policed
/// entity leaves one of them open. An entity is warned of, not refused: the program may mean it, and a unique value says
/// so with <c>across_tenants: true</c> (118), which is an error where there is nothing to warn of.
/// </summary>
internal static class PolicyWarnings
{
    private const string NoOverlap = $"postgres::{AnnotationCatalog.NoOverlap}";

    public static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<EntityModel> entities,
        ReferenceTargets targets,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions
    )
    {
        var tables = entities.Where(x => !x.IsTemplate).ToList();

        return tables
            .Where(x => x.Policies.Count > 0)
            .SelectMany(x =>
                ReferencesOf(x, targets, convention, sessions)
                    .Concat(UniqueValuesOf(x, targets, convention))
            )
            // One word is an error once, however many entities inherit the rule that has it.
            .Concat(
                InheritedProblems.ToldOnce(
                    tables.Where(x => UniqueRulesOf(x).Any(y => y.IsAcrossTenants)),
                    x => NeedlessWordsOf(x, targets, convention)
                )
            );
    }

    /// <summary>What a warning reads of a condition, as a condition that stands in no file.</summary>
    public static Expression ComparedAlone(Expression condition, LocationInfo nowhere) =>
        Equalities(condition)
            .Aggregate(
                (Expression)new LiteralExpression(LiteralKind.Boolean, "true", nowhere),
                (all, x) =>
                    new LogicalExpression(
                        LogicalOperator.And,
                        all,
                        new ComparisonExpression(
                            new NameExpression(
                                new EquatableArray<NameSegment>([new(x.Member, nowhere)]),
                                nowhere
                            ),
                            ComparisonOperator.Equal,
                            new SessionExpression(x.Session, nowhere),
                            nowhere
                        ),
                        nowhere
                    )
            );

    private static IEnumerable<DiagnosticInfo> ReferencesOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions
    )
    {
        var own = ComparedBy(entity);
        var ownColumns = ColumnsOf(entity, targets, convention);

        foreach (var reference in EntityColumns.ToOne(entity))
        {
            if (targets.Target(reference) is not { Policies.Count: > 0 } target)
            {
                continue;
            }

            var columns = targets.ColumnsOf(entity, reference, convention);
            var theirs = ComparedBy(target);
            var theirColumns = ColumnsOf(target, targets, convention);

            // For each session value that both compare, the column of one has to refer to the column of the other.
            var shared = (
                from mine in own
                from other in theirs
                where AreOne(mine.Session, entity, other.Session, target, sessions)
                select (Mine: mine.Member, Other: other.Member)
            ).ToList();

            var missing = shared
                .Where(pair =>
                    !columns.Any(x =>
                        ownColumns[pair.Mine].Contains(x.Column)
                        && theirColumns[pair.Other].Contains(x.Referenced)
                    )
                )
                .Select(pair =>
                    pair.Other == pair.Mine
                        ? $"'{pair.Other} shared'"
                        : $"'{pair.Other} shared with {pair.Mine}'"
                )
                .ToList();

            if (shared.Count > 0 && missing.Count == 0)
            {
                continue;
            }

            var message =
                shared.Count == 0
                    ? $"the policies of '{entity.Name}' and '{target.Name}' compare no session value in common, "
                        + "and the database checks a foreign key without policies"
                    : $"the database checks a foreign key without policies; share {string.Join(", ", missing)} "
                        + $"in 'by (...)' so that a row cannot refer to a '{target.Name}' of another value";

            yield return new DiagnosticInfo(
                DiagnosticDescriptors.ReferenceOutsidePolicy,
                reference.TargetLocation,
                new EquatableArray<string>([reference.Name, entity.Name, message])
            );
        }
    }

    // Two that name no module are one by their name, whatever setting each has; with a module, they are one by the setting
    // that holds them (123), whose name the database reads without regard to case.
    private static bool AreOne(
        SessionName mine,
        EntityModel entity,
        SessionName other,
        EntityModel target,
        IReadOnlyList<SessionValueModel> sessions
    )
    {
        if (mine.Module is null && other.Module is null)
        {
            return mine == other;
        }

        var module = entity.Module ?? string.Empty;
        var ofTarget = target.Module is { } named ? other.Of(named) : other;
        var seen = ofTarget.SeenFrom(module);

        return mine == seen
            || sessions.Named(mine) is { } one
                && sessions.Named(seen) is { } two
                && string.Equals(
                    one.Setting,
                    two.Setting,
                    System.StringComparison.OrdinalIgnoreCase
                );
    }

    private static IEnumerable<DiagnosticInfo> UniqueValuesOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    ) =>
        HeldAgainstThePolicies(entity, targets, convention)
            .Where(x => !x.IsWithinATenant && !x.Rule.IsAcrossTenants)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.UniqueOutsidePolicy,
                x.Rule.Location,
                new EquatableArray<string>([
                    x.Rule.Said,
                    entity.Name,
                    Listed(x.Rule.Members),
                    x.Compared.Count == 0
                        ? "every member that would tell tenants apart"
                        : Listed(x.Lacking),
                    Advice(x.Rule, x.Lacking),
                ])
            ));

    private static IEnumerable<DiagnosticInfo> NeedlessWordsOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    ) =>
        entity.Policies.Count == 0
            ? UniqueRulesOf(entity)
                .Where(x => x.IsAcrossTenants)
                .Select(x => Needless(x, $"'{entity.Name}', which has no policy"))
            : HeldAgainstThePolicies(entity, targets, convention)
                .Where(x => x.IsWithinATenant && x.Rule.IsAcrossTenants)
                .Select(x =>
                    Needless(
                        x.Rule,
                        $"'{entity.Name}', as the rule has {Listed(x.Compared)}, which its policy compares"
                    )
                );

    private static IEnumerable<HeldRule> HeldAgainstThePolicies(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var columnsOf = ColumnsOf(entity, targets, convention);
        var compared = ComparedBy(entity).Select(x => x.Member).Distinct().ToList();

        foreach (var rule in UniqueRulesOf(entity))
        {
            // What a function gives for the tenant does not tell two tenants apart (101).
            var columns = rule
                .Members.Where(columnsOf.ContainsKey)
                .SelectMany(x => columnsOf[x])
                .ToList();

            var lacking = compared.Where(x => columnsOf[x].Except(columns).Any()).ToList();

            yield return new HeldRule(rule, compared, lacking);
        }
    }

    private static DiagnosticInfo Needless(UniqueRule rule, string place) =>
        new(
            DiagnosticDescriptors.NeedlessAcrossTenants,
            rule.Location,
            new EquatableArray<string>([rule.Said, place])
        );

    // Both ways out: the member of the policy, where it compares one, or the word.
    private static string Advice(UniqueRule rule, IReadOnlyList<string> lacking)
    {
        const string word = $"'{AnnotationArguments.AcrossTenants}: true'";

        var place = rule.IsNamedAsRule ? "the rule" : "a 'unique' in 'rules'";

        if (rule.IsOfPeriods && lacking.Count > 0)
        {
            return $"add {Listed(lacking)} to the 'per:' of the rule, or {word} to the rule if it is meant for all tenants";
        }

        // A member has the unique of its scalar whatever the rules say, so a rule beside it is not enough.
        var first = rule.Scalar is { } scalar
            ? $"take '@{rule.Name}' off the scalar '{scalar}'; then, in each entity, "
            : string.Empty;

        if (!rule.IsNamedAsRule && rule.Members is [var member])
        {
            return first + AdviceOnMember(rule, member, lacking);
        }

        return lacking.Count == 0
            ? $"{first}if it is meant for all tenants, write {word} in {place}"
            : $"{first}add {Listed(lacking)} to {place}, or {word} if it is meant for all tenants";
    }

    // '@unique' takes neither another member nor the word (ORM624), so the whole rule that takes its place is shown.
    private static string AdviceOnMember(
        UniqueRule rule,
        string member,
        IReadOnlyList<string> lacking
    )
    {
        var instead = rule.Scalar is null ? $" in place of '@{rule.Name}'" : string.Empty;
        var acrossTenants = InRules([member, $"{AnnotationArguments.AcrossTenants}: true"]);

        return lacking.Count == 0
            ? $"if it is meant for all tenants, write {acrossTenants} in 'rules'{instead}"
            : $"write {InRules([.. lacking, member])} in 'rules'{instead}, or {acrossTenants} if it is meant for all tenants";

        string InRules(IEnumerable<string> said) =>
            $"'{rule.Name}({string.Join(", ", said.Concat(rule.Options))})'";
    }

    // What refuses a row for the sake of another one, which may be of another tenant.
    private static IEnumerable<UniqueRule> UniqueRulesOf(EntityModel entity) =>
        entity
            .Properties.SelectMany(member =>
                member
                    .Constraints.Where(x => x.Kind == ConstraintKind.Unique)
                    .Select(x => Constraint(x, [member.Name]))
            )
            .Concat(
                entity
                    .Constraints.Where(x => x.Kind == ConstraintKind.Unique)
                    .Select(x => Constraint(x, [.. x.Targets]))
            )
            // A partial unique index (063) refuses the value of another tenant as a constraint does.
            .Concat(
                entity
                    .Indexes.Where(x => x.IsUnique)
                    .Select(x => Index(x, AnnotationCatalog.Unique, x.Members))
            )
            // So does a rule of periods (108), of the period of another tenant.
            .Concat(
                entity
                    .Indexes.Where(x => x.IsNoOverlap)
                    .Select(x => Index(x, NoOverlap, x.Per.Any() ? x.Per : [x.Start, x.End]))
            );

    private static UniqueRule Constraint(
        ConstraintModel constraint,
        IReadOnlyList<string> members
    ) =>
        new(
            members,
            constraint.Location,
            AnnotationCatalog.Unique,
            constraint.IsNamedAsRule,
            constraint.IsAcrossTenants
        )
        {
            Scalar = constraint.Scalar,
            Options = OptionsOf(constraint.SqlName),
        };

    private static UniqueRule Index(
        IndexModel index,
        string name,
        IEnumerable<IndexMember> members
    ) =>
        new(
            [.. members.Select(x => x.Name)],
            index.Location,
            name,
            index.IsNamedAsRule,
            index.IsAcrossTenants
        )
        {
            Options = OptionsOf(index.SqlName),
        };

    private static IReadOnlyList<string> OptionsOf(string? name) =>
        name is null ? [] : [$"name: {TextLiteral.QuoteSchema(name)}"];

    private static string Listed(IEnumerable<string> members) =>
        string.Join(", ", members.Select(x => $"'{x}'"));

    // The members that a policy holds to a value of the session: 'member == session.name', alone or under '&&'. What
    // stands under '||' or '!' holds a row to nothing by itself.
    private static List<(string Member, SessionName Session)> ComparedBy(EntityModel entity) =>
        [.. entity.Policies.Where(x => !x.IsOfRoles).SelectMany(x => Equalities(x.Condition))];

    private static IEnumerable<(string Member, SessionName Session)> Equalities(
        Expression condition
    ) =>
        condition switch
        {
            GroupedExpression x => Equalities(x.Inner),
            LogicalExpression { Operator: LogicalOperator.And } x => Equalities(x.Left)
                .Concat(Equalities(x.Right)),
            ComparisonExpression { Operator: ComparisonOperator.Equal } x => Equality(
                    x.Left,
                    x.Right
                )
                .Concat(Equality(x.Right, x.Left)),
            _ => [],
        };

    private static IEnumerable<(string Member, SessionName Session)> Equality(
        Expression member,
        Expression session
    ) =>
        member is NameExpression { Segments.Count: 1 } name && session is SessionExpression value
            ? [(name.Segments[0].Text, value.Value)]
            : [];

    // A column tells what two members have in common, whichever of them declares it.
    private static Dictionary<string, IReadOnlyList<string>> ColumnsOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    ) =>
        EntityColumns.ColumnsByMember(
            entity,
            x => targets.ColumnsOf(entity, x, convention),
            convention
        );

    // A rule with the members that tell the rows apart which it holds against each other.
    private sealed record UniqueRule(
        IReadOnlyList<string> Members,
        LocationInfo Location,
        string Name,
        bool IsNamedAsRule,
        bool IsAcrossTenants
    )
    {
        /// <summary>The scalar that the member has it from, or null.</summary>
        public string? Scalar { get; init; }

        /// <summary>What else the rule says, as it is written.</summary>
        public IReadOnlyList<string> Options { get; init; } = [];

        public bool IsOfPeriods => Name == NoOverlap;

        public string Said => RuleNaming.Quoted(IsNamedAsRule, Name);
    }

    // A rule, the members that the policies compare, and those of them that the rule lacks.
    private sealed record HeldRule(
        UniqueRule Rule,
        IReadOnlyList<string> Compared,
        IReadOnlyList<string> Lacking
    )
    {
        public bool IsWithinATenant => Compared.Count > 0 && Lacking.Count == 0;
    }
}
