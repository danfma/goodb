using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The members that the extensions of a project compute of the rows of its entities and views (106). One of a trait or of an
/// abstract entity is of every entity that extends it.
/// </summary>
internal sealed class RowMembers
{
    private readonly ILookup<string, FunctionInModule> _byName;
    private readonly ProjectEntities? _project;

    /// <param name="declared">The members, in the order in which each was first declared.</param>
    /// <param name="project">What the types of the extensions mean; null where nobody reads a row.</param>
    public RowMembers(IReadOnlyList<FunctionInModule> declared, ProjectEntities? project)
    {
        Declared = declared;
        _byName = declared.ToLookup(x => x.Function.MemberName, System.StringComparer.Ordinal);
        _project = project;
    }

    /// <summary>All of them, in the order in which each was first declared.</summary>
    public IReadOnlyList<FunctionInModule> Declared { get; }

    /// <summary>Whether a row of some entity has a member of the name.</summary>
    public bool HasOneNamed(string name) => _byName.Contains(name);

    /// <summary>The members of the name, of whatever entity.</summary>
    public IEnumerable<FunctionInModule> Named(string name) => _byName[name];

    /// <summary>The entity, the template or the view whose rows have the member, or null where its name means none.</summary>
    public ProjectEntity? OwnerOf(FunctionInModule member) => _project?.Extended(member);

    /// <summary>The members of a row of the entity, with those of what it extends, in the order of their declarations.</summary>
    public IEnumerable<FunctionInModule> Of(CatalogEntity entity) =>
        entity.IsOfQueries ? [] : Among(Declared, entity);

    /// <summary>
    /// The member that a row of the entity has by the name, if any. One that the entity declares itself has the name first:
    /// the two are told where they are declared (<c>ORM371</c>).
    /// </summary>
    public FunctionInModule? Find(CatalogEntity entity, string name) =>
        entity.IsOfQueries || entity.HasMember(name) || !HasOneNamed(name)
            ? null
            : Among(_byName[name], entity).FirstOrDefault();

    private IEnumerable<FunctionInModule> Among(
        IEnumerable<FunctionInModule> members,
        CatalogEntity entity
    )
    {
        var origins = _project?.OriginsOf(entity.Module, entity.Model) ?? [];

        return members.Where(x => OwnerOf(x) is { } owner && IsAmong(owner, origins));
    }

    // By name: a view is another object once its query is read.
    private static bool IsAmong(ProjectEntity owner, IReadOnlyList<ProjectEntity> origins) =>
        origins.Any(x => x.Module == owner.Module && x.Model.Name == owner.Model.Name);
}
