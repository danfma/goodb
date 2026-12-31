using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The rules of <c>@checked_at(commit)</c> (097) that need more than the annotation. ORM684: a reference of an
/// <c>external entity</c>, whose foreign keys Goodb neither creates nor changes. ORM685: beside
/// <c>@when_deleted(restrict)</c>, which both databases check at once whatever the foreign key says.
/// </summary>
internal static class CheckTimeRules
{
    public static IEnumerable<DiagnosticInfo> Problems(EntityModel entity) =>
        EntityColumns
            .ToOne(entity)
            .Where(x => x.CheckTime == ForeignKeyCheckTime.Commit)
            .Select(x => ProblemOf(entity, x))
            .OfType<DiagnosticInfo>();

    private static DiagnosticInfo? ProblemOf(EntityModel entity, ReferenceModel reference)
    {
        if (entity.IsExternal)
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidCheckedAt,
                reference.CheckTimeLocation,
                new EquatableArray<string>([
                    reference.Name,
                    $"external entity '{entity.Name}' has no foreign key managed by Goodb",
                ])
            );
        }

        return reference.DeleteRule == ForeignKeyDeleteRule.Restrict
            ? new DiagnosticInfo(
                DiagnosticDescriptors.CheckedAtCommitWithRestrict,
                reference.CheckTimeLocation,
                new EquatableArray<string>([entity.Name, reference.Name])
            )
            : null;
    }
}
