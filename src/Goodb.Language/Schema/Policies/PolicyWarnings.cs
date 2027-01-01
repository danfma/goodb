using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;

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
        NamingConvention convention
    ) =>
        entities
            .Where(x => !x.IsTemplate)
            .SelectMany(x =>
                x.Policies.Count > 0
                    ? ReferencesOf(x, targets, convention)
                        .Concat(UniqueValuesOf(x, targets, convention))
                    : WithoutAPolicy(x)
            );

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
        NamingConvention convention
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
                where mine.Session == other.Session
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

    private static IEnumerable<DiagnosticInfo> UniqueValuesOf(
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
            var isWithinATenant = compared.Count > 0 && lacking.Count == 0;

            if (isWithinATenant && rule.IsAcrossTenants)
            {
                yield return Needless(
                    rule,
                    $"'{entity.Name}', as the rule has {Listed(compared)}, which its policy compares"
                );
            }

            if (isWithinATenant || rule.IsAcrossTenants)
            {
                continue;
            }

            yield return new DiagnosticInfo(
                DiagnosticDescriptors.UniqueOutsidePolicy,
                rule.Location,
                new EquatableArray<string>([
                    rule.Said,
                    entity.Name,
                    Listed(rule.Members),
                    compared.Count == 0
                        ? "every member that would tell tenants apart"
                        : Listed(lacking),
                    Advice(rule, lacking),
                ])
            );
        }
    }

    private static IEnumerable<DiagnosticInfo> WithoutAPolicy(EntityModel entity) =>
        UniqueRulesOf(entity)
            .Where(x => x.IsAcrossTenants)
            .Select(x => Needless(x, $"'{entity.Name}', which has no policy"));

    private static DiagnosticInfo Needless(UniqueRule rule, string place) =>
        new(
            DiagnosticDescriptors.NeedlessAcrossTenants,
            rule.Location,
            new EquatableArray<string>([rule.Said, place])
        );

    // Both ways out: the member of the policy, where it compares one, or the word.
    private static string Advice(UniqueRule rule, List<string> lacking)
    {
        const string word = $"'{AnnotationArguments.AcrossTenants}: true'";

        var place =
            rule.IsNamedAsRule ? "the rule"
            : rule.Members is [var member] ? $"a 'unique({member}, …)' in 'rules'"
            : "a 'unique' in 'rules'";

        if (rule.IsOfPeriods && lacking.Count > 0)
        {
            return $"add {Listed(lacking)} to the 'per:' of the rule, or {word} to the rule if it is meant for all tenants";
        }

        return lacking.Count == 0
            ? $"if it is meant for all tenants, write {word} in {place}"
            : $"add {Listed(lacking)} to {place}, or {word} if it is meant for all tenants";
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
        );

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
        );

    private static string Listed(IEnumerable<string> members) =>
        string.Join(", ", members.Select(x => $"'{x}'"));

    // The members that a policy holds to a value of the session: 'member == session.name', alone or under '&&'. What
    // stands under '||' or '!' holds a row to nothing by itself.
    private static List<(string Member, string Session)> ComparedBy(EntityModel entity) =>
        [.. entity.Policies.Where(x => !x.IsOfRoles).SelectMany(x => Equalities(x.Condition))];

    private static IEnumerable<(string Member, string Session)> Equalities(Expression condition) =>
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

    private static IEnumerable<(string Member, string Session)> Equality(
        Expression member,
        Expression session
    ) =>
        member is NameExpression { Segments.Count: 1 } name && session is SessionExpression value
            ? [(name.Segments[0].Text, value.Name)]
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
        public bool IsOfPeriods => Name == NoOverlap;

        public string Said => RuleNaming.Quoted(IsNamedAsRule, Name);
    }
}
