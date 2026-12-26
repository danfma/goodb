using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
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
        IReadOnlyList<SessionValueModel> sessions
    )
    {
        if (entity.Policies.Count == 0)
        {
            return [];
        }

        var members = EntityColumns.ConstraintMembers(entity, referred, convention);
        var problems = new List<DiagnosticInfo>();

        foreach (var policy in entity.Policies)
        {
            PolicyDefinition.Condition(
                policy,
                entity.Name,
                members,
                convention,
                sessions,
                problems
            );
        }

        var names = entity
            .Policies.Where(x => x.SqlName is not null)
            .GroupBy(x => x.SqlName!, System.StringComparer.Ordinal)
            .Select(x => x.First())
            .ToList();

        if (names.Count > 1 && !entity.IsTemplate)
        {
            problems.Add(
                new DiagnosticInfo(
                    DiagnosticDescriptors.TwoPolicyNames,
                    names[1].Location,
                    new EquatableArray<string>([entity.Name, names[0].SqlName!, names[1].SqlName!])
                )
            );
        }

        return problems;
    }
}
