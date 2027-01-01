using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Matching;

/// <summary>Which entity of the project is which of the migrations, by the names of modules and entities.</summary>
/// <param name="Pairs">Entities of both, the kept ones that come back included.</param>
/// <param name="NewEntities">Entities of the project that the migrations know nothing of.</param>
/// <param name="GoneEntities">Live entities that the project does not have.</param>
/// <param name="LeftBehind">Kept entities that stay kept, as they would come back.</param>
/// <param name="Moved">The modules that the project gives another database schema, live or coming back.</param>
internal sealed record SchemaMatch(
    IReadOnlyList<EntityPair> Pairs,
    IReadOnlyList<EntityShape> NewEntities,
    IReadOnlyList<EntityShape> GoneEntities,
    IReadOnlyList<EntityShape> LeftBehind,
    IReadOnlySet<string> Moved
)
{
    /// <summary>Those of the entities that left, live or kept, whose name a view of the project has (099).</summary>
    public IReadOnlyList<EntityShape> UnderViews { get; private init; } = [];

    /// <summary>The views that wait for a person to drop one of them.</summary>
    public IReadOnlySet<QualifiedEntityName> ViewsBehindATable { get; private init; } =
        new HashSet<QualifiedEntityName>();

    /// <summary>Whether an external view over a table was left for its readers to read the table of.</summary>
    public bool LeftReadersToATable { get; private init; }

    /// <param name="replayed">What the migrations give.</param>
    /// <param name="project">The schema of the project.</param>
    /// <param name="stationary">The modules that stay where they are, though the project moves them.</param>
    /// <param name="externalReadersWait">See <see cref="WaitingViews.BehindATable"/>.</param>
    public static SchemaMatch Between(
        ReplayedSchema replayed,
        SchemaShape project,
        IReadOnlySet<string> stationary,
        bool externalReadersWait
    )
    {
        var pairs = new List<EntityPair>();
        var added = new List<EntityShape>();

        // A module that moves takes its tables with it before anything else is written.
        var live = replayed.Live with
        {
            Modules =
            [
                .. replayed.Live.Modules.Select(x =>
                    stationary.Contains(x.Name) ? x : replayed.Moved(x, project.Module(x.Name))
                ),
            ],
        };

        foreach (var target in project.Entities)
        {
            var columns = replayed.KeptColumnsOf(target.Module, target.Name);

            if (live.Entity(target.Module, target.Name) is { } source)
            {
                pairs.Add(new EntityPair(source, target, Kept: null, columns));
            }
            else if (replayed.Kept(target.Module, target.Name) is { } kept)
            {
                var shape = replayed.ShapeOf(kept, SchemaAfter(target.Module));
                pairs.Add(new EntityPair(shape, target, kept, columns));
            }
            else
            {
                added.Add(target);
            }
        }

        // A module that the project declares with another database schema takes what is kept of it there too.
        string SchemaAfter(string module) =>
            !stationary.Contains(module) && project.Module(module) is { IsDeclared: true } declared
                ? declared.DatabaseSchema
                : replayed.SchemaOf(module);

        var gone = live.Entities.Where(x => project.Entity(x.Module, x.Name) is null).ToList();

        var leftBehind = replayed
            .KeptEntities.Where(x => project.Entity(x.Module, x.Entity.Name) is null)
            .Select(x => replayed.ShapeOf(x, SchemaAfter(x.Module)))
            .ToList();

        List<EntityShape> underViews =
        [
            .. gone.Concat(leftBehind)
                .Where(x => project.Views.Any(y => y.Module == x.Module && y.Name == x.Name)),
        ];

        var (behind, leftReaders) = WaitingViews.BehindATable(
            replayed,
            project,
            gone,
            underViews,
            externalReadersWait
        );

        return new SchemaMatch(pairs, added, gone, leftBehind, MovedModules(replayed, project))
        {
            UnderViews = underViews,
            ViewsBehindATable = behind,
            LeftReadersToATable = leftReaders,
        };
    }

    // A kept module that comes back under another database schema moves its tables too.
    private static HashSet<string> MovedModules(ReplayedSchema replayed, SchemaShape project) =>
        replayed
            .Live.Modules.Where(x => replayed.Moved(x, project.Module(x.Name)) != x)
            .Concat(
                project.Modules.Where(x =>
                    (x.Entities.Count > 0 || x.HasViews)
                    && replayed.IsKeptModule(x.Name)
                    && replayed.SchemaOf(x.Name) != x.DatabaseSchema
                )
            )
            .Select(x => x.Name)
            .ToHashSet();
}
