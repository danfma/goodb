using System.Collections.Generic;
using System.Linq;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>
/// What the schema of a project has that the one the migrations give has not, and the other way round, by the names of
/// modules, entities and members (specs/031, "The check the design stands on"). What is kept is in neither.
/// <c>create</c> does not use the whole of it: it is the check, apart from the planner, that the tests hold what
/// <c>create</c> writes to.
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

/// <summary>An entity of both sides.</summary>
/// <param name="Before">As the migrations give it.</param>
/// <param name="After">As the project declares it.</param>
internal sealed record EntityDifference(EntityShape Before, EntityShape After)
{
    public bool IsTableChanged => !Before.HasTableOf(After);

    public IReadOnlyList<MemberShape> NewMembers =>
        [.. After.Members.Where(x => Before.Member(x.Name) is null)];

    public IReadOnlyList<MemberShape> GoneMembers =>
        [.. Before.Members.Where(x => After.Member(x.Name) is null)];

    /// <summary>Members of both whose column, or a constraint over it alone, is not the same.</summary>
    public IReadOnlyList<string> ChangedMembers =>
        [
            .. After
                .Members.Where(x =>
                    Before.Member(x.Name) is { } old
                    && (
                        old != x
                        || !HaveTheSame(
                            Before.ConstraintsOf(x.Name).ToList(),
                            After.ConstraintsOf(x.Name).ToList()
                        )
                    )
                )
                .Select(x => x.Name),
        ];

    /// <summary>Constraints of the entity that the project has and the migrations do not, under that name.</summary>
    public IReadOnlyList<ComparedConstraint> NewConstraints =>
        Missing(After.ConstraintsOfTheEntity, Before.ConstraintsOfTheEntity.ToList());

    /// <summary>Constraints of the entity that the migrations give and the project does not have under that name.</summary>
    public IReadOnlyList<ComparedConstraint> GoneConstraints =>
        Missing(Before.ConstraintsOfTheEntity, After.ConstraintsOfTheEntity.ToList());

    public bool IsEmpty =>
        !IsTableChanged
        && NewMembers.Count == 0
        && GoneMembers.Count == 0
        && ChangedMembers.Count == 0
        && NewConstraints.Count == 0
        && GoneConstraints.Count == 0;

    private static bool HaveTheSame(
        IReadOnlyList<ComparedConstraint> before,
        IReadOnlyList<ComparedConstraint> after
    ) => Missing(before, after).Count == 0 && Missing(after, before).Count == 0;

    // Compared as sets: the order they are written in changes nothing.
    private static List<ComparedConstraint> Missing(
        IEnumerable<ComparedConstraint> of,
        IReadOnlyList<ComparedConstraint> among
    ) => [.. of.Where(x => !among.Any(x.IsSameAs))];
}
