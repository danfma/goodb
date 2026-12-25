using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// What the schema of a project has that the one the migrations give has not, and the other way round, by the names of
/// modules, entities and members (specs/031, "The check the design stands on"). What is kept is in neither.
/// It is the check, apart from the planner, that the tests hold what <c>create</c> writes to.
/// </summary>
/// <param name="NewModules">Modules with an entity that the migrations do not have.</param>
/// <param name="GoneModules">Modules that the migrations have and the project does not declare.</param>
/// <param name="MovedModules">Modules whose database schema is another.</param>
/// <param name="NewEntities">Entities of the project alone.</param>
/// <param name="GoneEntities">Entities of the migrations alone.</param>
/// <param name="ChangedEntities">Entities of both that do not say the same.</param>
internal sealed record SchemaDifference(
    IReadOnlyList<ModuleShape> NewModules,
    IReadOnlyList<ModuleShape> GoneModules,
    IReadOnlyList<ModuleChange> MovedModules,
    IReadOnlyList<EntityShape> NewEntities,
    IReadOnlyList<EntityShape> GoneEntities,
    IReadOnlyList<EntityDifference> ChangedEntities
)
{
    public bool IsEmpty =>
        NewModules.Count == 0
        && GoneModules.Count == 0
        && MovedModules.Count == 0
        && NewEntities.Count == 0
        && GoneEntities.Count == 0
        && ChangedEntities.Count == 0;

    /// <param name="replayed">What the migrations give.</param>
    /// <param name="project">The schema of the project.</param>
    /// <param name="declared">Every module that a file of the project declares, with an entity or not.</param>
    public static SchemaDifference Between(
        SchemaShape replayed,
        SchemaShape project,
        IReadOnlyCollection<string> declared
    )
    {
        var changed = project
            .Entities.Select(x => (Before: replayed.Entity(x.Module, x.Name), After: x))
            .Where(x => x.Before is not null)
            .Select(x => new EntityDifference(x.Before!, x.After))
            .Where(x => !x.IsEmpty)
            .ToList();

        return new SchemaDifference(
            [
                .. project.Modules.Where(x =>
                    x.Entities.Count > 0 && replayed.Module(x.Name) is null
                ),
            ],
            [.. replayed.Modules.Where(x => !declared.Contains(x.Name))],
            [
                .. project
                    .Modules.Select(x => (Before: replayed.Module(x.Name), After: x))
                    .Where(x =>
                        x.Before is not null
                        && x.After.IsDeclared
                        && x.Before.DatabaseSchema != x.After.DatabaseSchema
                    )
                    .Select(x => new ModuleChange(x.Before!, x.After)),
            ],
            [.. project.Entities.Where(x => replayed.Entity(x.Module, x.Name) is null)],
            [.. replayed.Entities.Where(x => project.Entity(x.Module, x.Name) is null)],
            changed
        );
    }
}

/// <summary>A module of both sides.</summary>
internal sealed record ModuleChange(ModuleShape Before, ModuleShape After);
