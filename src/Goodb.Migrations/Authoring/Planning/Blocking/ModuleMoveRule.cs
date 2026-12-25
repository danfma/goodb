using System.Linq;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// A module takes its tables to its new database schema at once, so none of it is written while one of them would
/// land on a kept table.
/// </summary>
internal static class ModuleMoveRule
{
    /// <returns>Whether another module is left in place.</returns>
    public static bool Apply(SchemaMatch match, Blockage blockage)
    {
        var unmoved = blockage.UnmovedModules.Count;

        // What is kept, comes back or is about to be kept.
        var kept = match
            .LeftBehind.Concat(match.Pairs.Where(x => x.IsRestored).Select(x => x.Source))
            .Concat(match.GoneEntities)
            .Concat(
                match
                    .Pairs.Where(x => blockage.UnmovedModules.Contains(x.Module))
                    .Select(x => x.Source)
            )
            .ToList();

        var live = match
            .Pairs.Where(x => !x.IsRestored)
            .Select(x => x.Source)
            .Concat(match.GoneEntities);

        var moving = live.Where(x =>
            match.Moved.Contains(x.Module) && !blockage.UnmovedModules.Contains(x.Module)
        );

        foreach (var entity in moving.ToList())
        {
            var taken = kept.FirstOrDefault(x =>
                x.QualifiedName != entity.QualifiedName && entity.CollidesOnTableWith(x)
            );

            if (taken is null)
            {
                continue;
            }

            var reason =
                $"Module `{entity.Module}` cannot move to the schema \"{entity.Table.Schema}\": `{entity.Name}` would "
                + $"take the table of the kept `{taken.QualifiedName}`.";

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

        return blockage.UnmovedModules.Count > unmoved;
    }
}
