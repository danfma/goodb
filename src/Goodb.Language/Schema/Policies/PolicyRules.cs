using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>What is wrong with the policies of an entity (041).</summary>
internal static class PolicyRules
{
    public static IEnumerable<DiagnosticInfo> Problems(
        EntityModel entity,
        ReferenceTargets referred,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions,
        TargetDatabase database
    )
    {
        if (entity.Policies.Count == 0)
        {
            return [];
        }

        // A policy is made on the table, which this project does not alter (049).
        if (entity.IsExternal)
        {
            return
            [
                new DiagnosticInfo(
                    DiagnosticDescriptors.PolicyOnExternalEntity,
                    entity.Policies[0].Location,
                    new EquatableArray<string>([entity.Name])
                ),
            ];
        }

        var members = EntityColumns.ConstraintMembers(entity, referred, convention);
        var problems = new List<DiagnosticInfo>();

        // A value of a scalar with two bases has no type to judge a condition by (131), and the scalar is refused.
        foreach (var policy in entity.Policies)
        {
            if (sessions.AreDisputed(SessionReads.Of(policy)))
            {
                problems.AddRange(UnknownValues(policy, entity, sessions));

                continue;
            }

            PolicyDefinition.Condition(
                policy,
                entity,
                members,
                convention,
                sessions,
                database,
                problems
            );
        }

        var names = entity
            .Policies.Where(x => !x.IsOfRoles && x.SqlName is not null)
            .GroupBy(x => x.SqlName!, System.StringComparer.Ordinal)
            .Select(x => x.First())
            .ToList();

        // A policy has a name on PostgreSQL alone (095).
        if (names.Count > 1 && !entity.IsTemplate && !database.IsSqliteAlone())
        {
            problems.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.TwoPolicyNames,
                    names[1].Location,
                    new EquatableArray<string>([entity.Name, names[0].SqlName!, names[1].SqlName!])
                )
            );
        }

        // A template is no table yet: what it is used in has to have the rest.
        if (!entity.IsTemplate)
        {
            problems.AddRange(ProblemsOfRoles(entity));
        }

        return problems;
    }

    /// <summary>
    /// The policies that are given one name in the table of each entity, told once where several entities inherit them.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> NameClashes(
        IEnumerable<EntityModel> entities,
        NamingConvention convention
    ) =>
        InheritedProblems.ToldOnce(
            entities,
            x => NameClashes(x, convention),
            // A derived name holds that of the table, so only one that is written tells two reasons apart.
            x =>
                PoliciesOfTakenNames(x, convention)
                    .Select(y =>
                        NameClash(y.Policy, string.Empty, y.Policy.SqlName ?? string.Empty)
                    )
        );

    /// <summary>
    /// The policies of one table that are given one name. The names derive from that of the entity, so these are judged
    /// apart from <see cref="Problems"/>, whose reasons are told apart without it.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> NameClashes(
        EntityModel entity,
        NamingConvention convention
    ) =>
        PoliciesOfTakenNames(entity, convention)
            .Select(x => NameClash(x.Policy, entity.Name, x.Name));

    private static DiagnosticInfo NameClash(PolicyModel policy, string entity, string name) =>
        new(
            DiagnosticDescriptors.TwoPoliciesOfOneName,
            policy.Location,
            new EquatableArray<string>([entity, name])
        );

    private static IEnumerable<(PolicyModel Policy, string Name)> PoliciesOfTakenNames(
        EntityModel entity,
        NamingConvention convention
    )
    {
        var ofRoles = entity.Policies.Where(x => x.IsOfRoles).ToList();

        if (entity.IsTemplate || ofRoles.Count == 0)
        {
            yield break;
        }

        var table = EntityTables.NameOf(entity, convention);
        var taken = new HashSet<string>(System.StringComparer.Ordinal);

        if (entity.Policies.Any(x => !x.IsOfRoles))
        {
            taken.Add(ConstraintNames.AsStored(PolicyDefinition.NameOfGeneral(entity, table)));
        }

        foreach (var policy in ofRoles)
        {
            var name = PolicyDefinition.NameOf(policy, table);

            if (!taken.Add(ConstraintNames.AsStored(name)))
            {
                yield return (policy, name);
            }
        }
    }

    // What the policies with 'to:' ask of the others (065).
    private static IEnumerable<DiagnosticInfo> ProblemsOfRoles(EntityModel entity)
    {
        var ofRoles = entity.Policies.Where(x => x.IsOfRoles).ToList();

        if (ofRoles.Count == 0)
        {
            yield break;
        }

        if (entity.Policies.All(x => x.IsOfRoles))
        {
            yield return new DiagnosticInfo(
                DiagnosticDescriptors.PolicyOfRolesAlone,
                ofRoles[0].Location,
                new EquatableArray<string>([entity.Name])
            );
        }
    }

    private static IEnumerable<DiagnosticInfo> UnknownValues(
        PolicyModel policy,
        EntityModel entity,
        IReadOnlyList<SessionValueModel> sessions
    ) =>
        policy
            .Condition.DescendantsAndSelf()
            .OfType<SessionExpression>()
            .Where(x => sessions.Named(x.Value) is null)
            .Select(x => sessions.Unknown(x.Value, entity, x.Location));
}
