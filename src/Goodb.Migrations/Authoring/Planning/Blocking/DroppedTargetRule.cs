using System.Linq;
using Goodb.Migrations.Authoring.Matching;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>A column whose reference was to an entity that was dropped has to go before anything else is done.</summary>
internal static class DroppedTargetRule
{
    public static void Apply(SchemaMatch match, Blockage blockage)
    {
        foreach (var pair in match.Pairs)
        {
            var dropped = (pair.Kept?.References ?? [])
                .Concat(
                    pair.KeptColumns.Where(x =>
                        pair.Target.Member(x.Member) is { IsReference: true } member
                        && x.Target?.Name == member.Type
                    )
                )
                .Where(x => x.Target is { Entity: null });

            foreach (var column in dropped)
            {
                blockage.Block(
                    pair.QualifiedName,
                    $"`{pair.Name}.{column.Member}` referred to a {column.Target!.Name} that was dropped: its column "
                        + "has to go first, with its data."
                );

                blockage.Block(
                    pair.QualifiedName,
                    $"alter entity {pair.Name} {{ drop {column.Member}; }}"
                );
            }
        }
    }
}
