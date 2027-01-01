using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The entities whose key is another, and with them every member that <c>alter</c> and <c>restore</c> cannot write.
/// </summary>
internal sealed class KeyRedefinitions
{
    private readonly SchemaShape _project;
    private readonly HashSet<QualifiedEntityName> _entities;
    private readonly UnfollowedMembers _unfollowed;

    private KeyRedefinitions(
        SchemaShape project,
        HashSet<QualifiedEntityName> entities,
        UnfollowedMembers unfollowed
    )
    {
        _project = project;
        _entities = entities;
        _unfollowed = unfollowed;
    }

    /// <param name="writable">The entities whose changes are written now.</param>
    /// <param name="project">The schema of the project.</param>
    /// <param name="unfollowed">The references whose columns only the SQL of a person gives the type of the key.</param>
    public static KeyRedefinitions Of(
        IEnumerable<EntityPair> writable,
        SchemaShape project,
        UnfollowedMembers unfollowed
    ) =>
        new(
            project,
            [
                .. writable
                    .Where(x => x.HasAnotherKey || unfollowed.AreInTheKeyOf(x))
                    .Select(x => x.QualifiedName),
            ],
            unfollowed
        );

    /// <summary>Whether what refers to the entity depends on a <c>declare</c>.</summary>
    private bool Has(QualifiedEntityName entity) => _entities.Contains(entity);

    public bool IsReferredBy(EntityShape entity) =>
        entity.Members.Any(x => x.IsReference && Has(entity.TargetOf(x)));

    /// <summary>
    /// The new entities that wait for the <c>declare</c>: those that refer to an entity of it, and those that refer to one
    /// that waits. A foreign key is created before the <c>run</c>, when both tables have to be there.
    /// </summary>
    /// <param name="created">The new entities.</param>
    /// <param name="externals">The external entities that are declared right before the <c>declare</c>.</param>
    public IReadOnlySet<QualifiedEntityName> WaitingAmong(
        IReadOnlyList<EntityShape> created,
        ExternalKeyChanges externals
    )
    {
        var waiting = new HashSet<QualifiedEntityName>();

        while (created.FirstOrDefault(IsNextToWait) is { } next)
        {
            waiting.Add(next.QualifiedName);
        }

        return waiting;

        bool IsNextToWait(EntityShape entity) =>
            !waiting.Contains(entity.QualifiedName)
            && (
                IsReferredBy(entity)
                || externals.AreReferredBy(entity)
                || entity.Members.Any(x => x.IsReference && waiting.Contains(entity.TargetOf(x)))
            );
    }

    public DeclaredMembers DeclaredIn(EntityPair pair)
    {
        var declared = new HashSet<string>();

        foreach (var member in pair.Target.Members)
        {
            if (pair.Source.Member(member.Name) is { } old)
            {
                if (!ColumnAlteration.Allows(old, member))
                {
                    declared.Add(member.Name);
                }
            }
            else if (!member.IsComputed && pair.KeptColumn(member.Name) is { } kept)
            {
                if (member.IsGenerated || !AllowsRestore(kept, pair.Target, member))
                {
                    declared.Add(member.Name);
                }
            }
        }

        if (!pair.Source.HasKeyOf(pair.Target))
        {
            declared.UnionWith(pair.Source.Key);
            declared.UnionWith(pair.Target.Key);
        }

        declared.UnionWith(_unfollowed.DeclaredOf(pair));

        // A reference takes the type of the key of its target, so it is restated beside the change of the key.
        declared.UnionWith(
            pair.Source.Members.Where(x => x.IsReference && Has(pair.Source.TargetOf(x)))
                .Select(x => x.Name)
        );

        return new DeclaredMembers(declared);
    }

    private bool AllowsRestore(KeptColumn kept, EntityShape entity, MemberShape member)
    {
        var target = member.IsReference ? _project.Entity(entity.Module, member.Type) : null;

        return ColumnAlteration.Allows(kept, member, entity, target);
    }
}
