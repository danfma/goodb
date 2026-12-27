using System.Linq;
using Goodb.Migrations.Authoring.Matching;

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
        }
    }
}
