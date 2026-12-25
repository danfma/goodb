using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The entities whose key is another, and with them every member that <c>alter</c> and <c>restore</c> cannot write.
/// </summary>
internal sealed class KeyRedefinitions
{
    private readonly SchemaShape _project;
    private readonly HashSet<string> _entities;

    private KeyRedefinitions(SchemaShape project, HashSet<string> entities)
    {
        _project = project;
        _entities = entities;
    }

    /// <param name="writable">The entities whose changes are written now.</param>
    /// <param name="project">The schema of the project.</param>
    public static KeyRedefinitions Of(IEnumerable<EntityPair> writable, SchemaShape project) =>
        new(project, [.. writable.Where(IsRedefined).Select(x => x.QualifiedName)]);

    /// <summary>Whether what refers to the entity depends on a <c>declare</c>.</summary>
    public bool Has(string module, string entity) => _entities.Contains($"{module}.{entity}");

    public bool IsReferredBy(EntityShape entity) =>
        entity.Members.Any(x => x.IsReference && Has(entity.Module, x.Type));

    public DeclaredMembers DeclaredIn(EntityPair pair)
    {
        var declared = new HashSet<string>();

        foreach (var member in pair.Target.Members)
        {
            if (pair.Source.Member(member.Name) is { } old)
            {
                if (!TypeWidening.Allows(old, member))
                {
                    declared.Add(member.Name);
                }
            }
            else if (pair.KeptColumn(member.Name) is { } kept)
            {
                if (
                    member.IsGenerated
                    || !TypeWidening.Allows(kept, member, KeyTypeOf(pair.Module, member))
                )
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

    private static bool IsRedefined(EntityPair pair) =>
        !pair.Source.Key.SequenceEqual(pair.Target.Key)
        || pair.Source.Key.Any(x =>
            pair.Target.Member(x) is { } member
            && !TypeWidening.Allows(pair.Source.Member(x)!, member)
        );

    private string? KeyTypeOf(string module, MemberShape member) =>
        member.IsReference && _project.Entity(module, member.Type) is { Key.Count: 1 } target
            ? target.Member(target.Key[0])!.Type
            : null;
}
