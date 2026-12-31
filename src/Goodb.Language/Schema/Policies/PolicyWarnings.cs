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
/// entity leaves one of them open. An entity is warned of, not refused: the program may mean it.
/// </summary>
internal static class PolicyWarnings
{
    public static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<EntityModel> entities,
        ReferenceTargets targets,
        NamingConvention convention
    ) =>
        entities
            .Where(x => !x.IsTemplate && x.Policies.Count > 0)
            .SelectMany(x =>
                ReferencesOf(x, targets, convention).Concat(UniqueValuesOf(x, targets, convention))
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

        var declared = entity
            .Properties.SelectMany(member =>
                member
                    .Constraints.Where(x => x.Kind == ConstraintKind.Unique)
                    .Select(x =>
                        (
                            Members: (IReadOnlyList<string>)[member.Name],
                            x.Location,
                            Said: RuleNaming.Quoted(x.IsNamedAsRule, "unique")
                        )
                    )
            )
            .Concat(
                entity
                    .Constraints.Where(x => x.Kind == ConstraintKind.Unique)
                    .Select(x =>
                        (
                            Members: (IReadOnlyList<string>)[.. x.Targets],
                            x.Location,
                            Said: RuleNaming.Quoted(x.IsNamedAsRule, "unique")
                        )
                    )
            )
            // A partial unique index (063) refuses the value of another tenant as a constraint does.
            .Concat(
                entity
                    .Indexes.Where(x => x.IsUnique)
                    .Select(x =>
                        (
                            Members: (IReadOnlyList<string>)[.. x.Members.Select(y => y.Name)],
                            x.Location,
                            Said: RuleNaming.Quoted(x.IsNamedAsRule, "unique")
                        )
                    )
            )
            // So does a rule of periods (108), of the period of another tenant.
            .Concat(
                entity
                    .Indexes.Where(x => x.IsNoOverlap)
                    .Select(x =>
                        (
                            Members: (IReadOnlyList<string>)
                                [.. (x.Per.Any() ? x.Per : [x.Start, x.End]).Select(y => y.Name)],
                            x.Location,
                            Said: RuleNaming.Quoted(
                                x.IsNamedAsRule,
                                $"postgres::{AnnotationCatalog.NoOverlap}"
                            )
                        )
                    )
            );

        foreach (var (members, location, said) in declared)
        {
            // What a function gives for the tenant does not tell two tenants apart (101).
            var columns = members
                .Where(columnsOf.ContainsKey)
                .SelectMany(x => columnsOf[x])
                .ToList();

            var lacking = compared.Where(x => columnsOf[x].Except(columns).Any()).ToList();

            if (compared.Count > 0 && lacking.Count == 0)
            {
                continue;
            }

            yield return new DiagnosticInfo(
                DiagnosticDescriptors.UniqueOutsidePolicy,
                location,
                new EquatableArray<string>([
                    said,
                    entity.Name,
                    Listed(members),
                    compared.Count == 0
                        ? "every member that would tell tenants apart"
                        : Listed(lacking),
                ])
            );
        }
    }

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
}
