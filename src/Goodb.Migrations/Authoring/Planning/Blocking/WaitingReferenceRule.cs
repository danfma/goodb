using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// A reference that is new, or comes back, needs its target and the key of it: one that is not written yet has neither
/// for sure.
/// </summary>
internal static class WaitingReferenceRule
{
    public static void Apply(SchemaMatch match, Blockage blockage)
    {
        var waitedFor = match
            .NewEntities.Concat(
                match
                    .Pairs.Where(x => x.IsRestored || !x.Source.Key.SequenceEqual(x.Target.Key))
                    .Select(x => x.Target)
            )
            .Select(x => x.QualifiedName)
            .ToHashSet();

        var referrers = match
            .NewEntities.Select(x => (Target: x, Source: default(EntityShape)))
            .Concat(
                match.Pairs.Select(x =>
                    (x.Target, Source: x.IsRestored ? null : (EntityShape?)x.Source)
                )
            )
            .ToList();

        var grows = true;

        while (grows)
        {
            grows = false;

            foreach (var (entity, source) in referrers)
            {
                if (blockage.Holds(entity.QualifiedName))
                {
                    continue;
                }

                if (AwaitedBy(entity, source, waitedFor, blockage) is { } target)
                {
                    blockage.Block(
                        entity.QualifiedName,
                        $"`{entity.Name}` waits for `{target}`, which is not written yet."
                    );

                    grows = true;
                }
            }
        }
    }

    // The target of the first new reference of the entity that is blocked.
    private static string? AwaitedBy(
        EntityShape entity,
        EntityShape? source,
        HashSet<QualifiedEntityName> waitedFor,
        Blockage blockage
    ) =>
        entity
            .Members.FirstOrDefault(x =>
                x.IsReference
                && source?.Member(x.Name)?.Type != x.Type
                && blockage.Holds(QualifiedEntityName.Meant(entity.Module, x.Type))
                && waitedFor.Contains(QualifiedEntityName.Meant(entity.Module, x.Type))
            )
            ?.Type;
}
