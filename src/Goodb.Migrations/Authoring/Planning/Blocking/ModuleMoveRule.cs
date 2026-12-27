using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// A module takes its tables to its new database schema at once, the kept ones with them, and the modules move one
/// after another. Two live tables may be in one place between two moves, as modules exchange their schemas; a kept one
/// may not at any point, so a module stays where it is while its move would do that.
/// </summary>
internal static class ModuleMoveRule
{
    /// <summary>Leaves in place each module that cannot move at its turn.</summary>
    /// <param name="match">The entities with each table where the moves would leave it.</param>
    /// <param name="before">The same with each table where it is now.</param>
    /// <param name="moving">The modules that move, in the order they are written.</param>
    /// <param name="blockage">Takes each module that stays.</param>
    public static void Apply(
        SchemaMatch match,
        SchemaMatch before,
        IReadOnlyList<ModuleShape> moving,
        Blockage blockage
    )
    {
        // What is kept, comes back or is about to be kept: each is kept while the modules move, or right after.
        var kept = match
            .LeftBehind.Concat(match.Pairs.Where(x => x.IsRestored).Select(x => x.Source))
            .Concat(match.GoneEntities)
            .Select(x => x.QualifiedName)
            .ToHashSet();

        var now = TablesOf(before);
        var moved = TablesOf(match);

        foreach (var module in moving)
        {
            var arriving = moved.Values.Where(x => x.Module == module.Name).ToList();
            var others = now.Values.Where(x => x.Module != module.Name).ToList();

            var clash = arriving
                .SelectMany(x => others, (entity, other) => (Entity: entity, Taken: other))
                .FirstOrDefault(x =>
                    x.Entity.SharesATableNameWith(x.Taken)
                    && (
                        kept.Contains(x.Entity.QualifiedName)
                        || kept.Contains(x.Taken.QualifiedName)
                        || blockage.UnmovedModules.Contains(x.Taken.Module)
                    )
                );

            if (clash.Entity is null)
            {
                foreach (var entity in arriving)
                {
                    now[entity.QualifiedName] = entity;
                }

                continue;
            }

            LeaveInPlace(match, blockage, clash.Entity, clash.Taken, kept);
        }
    }

    private static Dictionary<QualifiedEntityName, EntityShape> TablesOf(SchemaMatch match) =>
        match
            .Pairs.Select(x => x.Source)
            .Concat(match.GoneEntities)
            .Concat(match.LeftBehind)
            .ToDictionary(x => x.QualifiedName);

    private static void LeaveInPlace(
        SchemaMatch match,
        Blockage blockage,
        EntityShape entity,
        EntityShape taken,
        HashSet<QualifiedEntityName> kept
    )
    {
        var holder = kept.Contains(taken.QualifiedName) ? "the kept " : string.Empty;

        var reason =
            $"Module `{entity.Module}` cannot move to the schema \"{entity.Table.Schema}\": `{entity.Name}` would "
            + (
                entity.CollidesOnTableWith(taken)
                    ? $"take the table of {holder}`{taken.QualifiedName}`."
                    : $"take the name of a table of {holder}`{taken.QualifiedName}`."
            );

        var waiting = match
            .NewEntities.Concat(match.Pairs.Select(x => x.Target))
            .Where(x => x.Module == entity.Module)
            .Select(x => x.QualifiedName)
            .ToList();

        blockage.LeaveInPlace(entity.Module);

        if (waiting.Count == 0)
        {
            blockage.BlockModule(entity.Module, reason);
        }

        foreach (var name in waiting)
        {
            blockage.Block(name, reason);
        }
    }
}
