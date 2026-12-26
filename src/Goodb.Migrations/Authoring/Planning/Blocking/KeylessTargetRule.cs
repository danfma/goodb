using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Schema;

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
                blockage.BlockUntilDropped(
                    pair,
                    column,
                    $"refers to {column.Target!.Name}, which has no key that it could hold"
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
            ? EntityColumns.HasIdentity(target.Model)
            : replayed.HasKey(module, entity);
}
