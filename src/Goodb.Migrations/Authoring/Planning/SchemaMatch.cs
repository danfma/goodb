using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>Which entity of the project is which of the migrations, by the names of modules and entities.</summary>
/// <param name="Pairs">Entities of both, the kept ones that come back included.</param>
/// <param name="NewEntities">Entities of the project that the migrations know nothing of.</param>
/// <param name="GoneEntities">Live entities that the project does not have.</param>
/// <param name="LeftBehind">Kept entities that stay kept, as they would come back.</param>
internal sealed record SchemaMatch(
    IReadOnlyList<EntityPair> Pairs,
    IReadOnlyList<EntityShape> NewEntities,
    IReadOnlyList<EntityShape> GoneEntities,
    IReadOnlyList<EntityShape> LeftBehind
)
{
    /// <param name="replayed">What the migrations give.</param>
    /// <param name="project">The schema of the project.</param>
    public static SchemaMatch Between(ReplayedSchema replayed, SchemaShape project)
    {
        var pairs = new List<EntityPair>();
        var added = new List<EntityShape>();

        // A module that moves takes its tables with it before anything else is written.
        var live = new SchemaShape([
            .. replayed.Live.Modules.Select(x => replayed.Moved(x, project.Module(x.Name))),
        ]);

        foreach (var target in project.Entities)
        {
            var columns = replayed.KeptColumnsOf(target.Module, target.Name);

            if (live.Entity(target.Module, target.Name) is { } source)
            {
                pairs.Add(new EntityPair(source, target, Kept: null, columns));
            }
            else if (replayed.Kept(target.Module, target.Name) is { } kept)
            {
                var shape = replayed.ShapeOf(kept, project.Module(target.Module)!.DatabaseSchema);
                pairs.Add(new EntityPair(shape, target, kept, columns));
            }
            else
            {
                added.Add(target);
            }
        }

        return new SchemaMatch(
            pairs,
            added,
            [.. live.Entities.Where(x => project.Entity(x.Module, x.Name) is null)],
            [
                .. replayed
                    .KeptEntities.Where(x => project.Entity(x.Module, x.Entity.Name) is null)
                    .Select(x => replayed.ShapeOf(x, replayed.SchemaOf(x.Module))),
            ]
        );
    }
}
