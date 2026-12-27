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

    private KeyRedefinitions(SchemaShape project, HashSet<QualifiedEntityName> entities)
    {
        _project = project;
        _entities = entities;
    }

    /// <param name="writable">The entities whose changes are written now.</param>
    /// <param name="project">The schema of the project.</param>
    public static KeyRedefinitions Of(IEnumerable<EntityPair> writable, SchemaShape project) =>
        new(project, [.. writable.Where(x => x.HasAnotherKey).Select(x => x.QualifiedName)]);

    /// <summary>Whether what refers to the entity depends on a <c>declare</c>.</summary>
    public bool Has(string module, string entity) =>
        _entities.Contains(QualifiedEntityName.Meant(module, entity));

    public bool IsReferredBy(EntityShape entity) =>
        entity.Members.Any(x => x.IsReference && Has(entity.Module, x.Type));

    /// <summary>
    /// The new entities that wait for the <c>declare</c>: those that refer to an entity of it, and those that refer to one
    /// that waits. A foreign key is created before the <c>run</c>, when both tables have to be there.
    /// </summary>
    public IReadOnlySet<QualifiedEntityName> WaitingAmong(IReadOnlyList<EntityShape> created)
    {
        var waiting = new HashSet<QualifiedEntityName>();

        while (created.FirstOrDefault(IsNextToWait) is { } next)
        {
            waiting.Add(next.QualifiedName);
        }

        return waiting;

        bool IsNextToWait(EntityShape entity) =>
            !waiting.Contains(entity.QualifiedName)
            && entity.Members.Any(x =>
                x.IsReference
                && (
                    Has(entity.Module, x.Type)
                    || waiting.Contains(QualifiedEntityName.Meant(entity.Module, x.Type))
                )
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
            else if (pair.KeptColumn(member.Name) is { } kept)
            {
                if (member.IsGenerated || !AllowsRestore(kept, pair.Target, member))
                {
                    declared.Add(member.Name);
                }
            }
        }

        if (!pair.Source.Key.SequenceEqual(pair.Target.Key))
        {
            declared.UnionWith(pair.Source.Key);
            declared.UnionWith(pair.Target.Key);
        }

        // A reference takes the type of the key of its target, so it is restated beside the change of the key.
        declared.UnionWith(
            pair.Source.Members.Where(x => x.IsReference && Has(pair.Module, x.Type))
                .Select(x => x.Name)
        );

        return new DeclaredMembers(declared);
    }

    private bool AllowsRestore(KeptColumn kept, EntityShape entity, MemberShape member)
    {
        var target = member.IsReference ? _project.Entity(entity.Module, member.Type) : null;

        return ColumnAlteration.Allows(
            kept,
            member,
            entity,
            target?.SingleKeyType,
            target?.SingleKeyColumnType
        );
    }
}
