using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>A column whose reference was to an entity that was dropped has to go before anything else is done.</summary>
internal static class DroppedTargetRule
{
    public static void Apply(SchemaMatch match, Blockage blockage)
    {
        foreach (var pair in match.Pairs.Where(x => !x.IsDeclaredWhole))
        {
            var dropped = (pair.Kept?.References ?? [])
                .Concat(
                    pair.KeptColumns.Where(x =>
                        pair.Target.Member(x.Member) is { IsReference: true } member
                        && x.Target?.HasNameOf(pair.Target.TargetOf(member)) == true
                    )
                )
                .Where(x => x.Target is { Entity: null });

            foreach (var column in dropped)
            {
                blockage.BlockUntilDropped(
                    pair,
                    column,
                    $"referred to a {column.Target!.Name} that was dropped"
                );
            }

            BlockShared(pair, blockage);
        }
    }

    // One that shares every part has no column: its foreign key is what a 'drop' takes away.
    private static void BlockShared(EntityPair pair, Blockage blockage)
    {
        var dropped = (pair.Kept?.Shared ?? new Dictionary<string, SharedReferenceKept>())
            .Where(x => x.Value.Target.Entity is null)
            .OrderBy(x => x.Key, StringComparer.Ordinal);

        foreach (var (member, shared) in dropped)
        {
            blockage.Block(
                pair.QualifiedName,
                $"`{pair.Name}.{member}` referred to a {shared.Target.Name} that was dropped: "
                    + "its foreign key has to go first."
            );

            blockage.Block(pair.QualifiedName, $"alter entity {pair.Name} {{ drop {member}; }}");
        }
    }
}
