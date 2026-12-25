using System.Linq;
using Goodb.Migrations.Authoring.Matching;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// <c>restore entity</c> brings every reference of the entity, and one to an entity without a key cannot come.
/// </summary>
internal static class KeylessTargetRule
{
    public static void Apply(SchemaMatch match, ReplayedSchema replayed, Blockage blockage)
    {
        foreach (var pair in match.Pairs.Where(x => x.IsRestored))
        {
            var keyless = pair.Kept!.References.Where(x =>
                x.Target is { Entity: not null }
                && !HasKeyAfterwards(match, replayed, pair.Module, x.Target.Name)
            );

            foreach (var column in keyless)
            {
                blockage.Block(
                    pair.QualifiedName,
                    $"`{pair.Name}.{column.Member}` refers to {column.Target!.Name}, which has no key of one member: its "
                        + "column has to go first, with its data."
                );

                blockage.Block(
                    pair.QualifiedName,
                    $"alter entity {pair.Name} {{ drop {column.Member}; }}"
                );
            }
        }
    }

    private static bool HasKeyAfterwards(
        SchemaMatch match,
        ReplayedSchema replayed,
        string module,
        string entity
    ) =>
        match
            .Pairs.Select(x => x.Target)
            .Concat(match.NewEntities)
            .FirstOrDefault(x => x.Module == module && x.Name == entity)
            is { } target
            ? target.Key.Count == 1
            : replayed.HasSingleKey(module, entity);
}
