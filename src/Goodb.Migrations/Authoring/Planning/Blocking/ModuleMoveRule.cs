using System.Linq;
using Goodb.Migrations.Authoring.Matching;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>
/// A module takes its tables to its new database schema at once, the kept ones with them, so it stays where it is
/// while one of them would land on a table that is in that schema.
/// </summary>
internal static class ModuleMoveRule
{
    /// <summary>Leaves in place each module that cannot move while the others of <paramref name="match"/> do.</summary>
    public static void Apply(SchemaMatch match, Blockage blockage)
    {
        // What is kept, or comes back.
        var kept = match
            .LeftBehind.Concat(match.Pairs.Where(x => x.IsRestored).Select(x => x.Source))
            .ToList();

        var live = match.Pairs.Where(x => !x.IsRestored).ToList();

        // What is in a table that no move of this migration frees: the kept, what is about to be, what stays in its
        // module and what keeps its table in a module that does not move.
        var standing = kept.Concat(match.GoneEntities)
            .Concat(
                live.Where(x =>
                        blockage.UnmovedModules.Contains(x.Module)
                        || (!match.Moved.Contains(x.Module) && x.Source.HasTableOf(x.Target))
                    )
                    .Select(x => x.Source)
            )
            .ToList();

        var moving = live.Select(x => x.Source)
            .Concat(match.GoneEntities)
            .Concat(kept)
            .Where(x =>
                match.Moved.Contains(x.Module) && !blockage.UnmovedModules.Contains(x.Module)
            )
            .ToList();

        foreach (var entity in moving)
        {
            var taken = standing.FirstOrDefault(x =>
                x.QualifiedName != entity.QualifiedName && entity.CollidesOnTableWith(x)
            );

            if (taken is null)
            {
                continue;
            }

            var holder = kept.Contains(taken) ? "the kept " : string.Empty;

            var reason =
                $"Module `{entity.Module}` cannot move to the schema \"{entity.Table.Schema}\": `{entity.Name}` would "
                + $"take the table of {holder}`{taken.QualifiedName}`.";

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
}
