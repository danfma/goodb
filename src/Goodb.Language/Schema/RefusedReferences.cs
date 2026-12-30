using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Which to-one references the rules of a schema refuse, so that they hold no key of their target, and which of those
/// are refused only for what is wrong with another one (086).
/// </summary>
internal sealed class RefusedReferences(ReferenceTargets targets, NamingConvention convention)
{
    /// <summary>
    /// Whether an error of the schema says that the reference cannot hold the key of its target: a rule of
    /// <see cref="SchemaValidator"/> that comes to that has to be here too.
    /// </summary>
    public bool Contains(EntityModel owner, ReferenceModel reference)
    {
        if (
            reference.IsAmbiguous
            || targets.Target(reference) is not { } target
            || reference.HasRemovedSharedForm
            || RemovedReferenceForm.Diagnose(reference, target) is not null
        )
        {
            return true;
        }

        if (reference.HasExplicitKey)
        {
            return targets.SharedProblemOf(owner, reference, convention) is { HoldsColumns: false };
        }

        return EntityColumns.KeyNames(target).Count switch
        {
            0 => true,
            1 => false,
            _ => targets.KeyOf(target, convention).Problem != KeyProblem.None,
        };
    }

    /// <summary>
    /// Whether the reference is read through one that is refused for a reason of its own, which is what has to be
    /// corrected. References that are refused for each other have no such reason, and each is reported.
    /// </summary>
    public bool FollowsFromAnother(EntityModel owner, ReferenceModel reference)
    {
        var followed = new HashSet<(EntityModel Owner, string Member)>(
            ReferenceMemberIdentity<EntityModel>.Instance
        )
        {
            (owner, reference.Name),
        };

        var pending = new Queue<(EntityModel Owner, ReferenceModel Reference)>(
            RefusedOnTheWay(owner, reference)
        );

        while (pending.Count > 0)
        {
            var (holder, refused) = pending.Dequeue();

            if (!followed.Add((holder, refused.Name)))
            {
                continue;
            }

            var further = RefusedOnTheWay(holder, refused);

            if (further.Count == 0)
            {
                return true;
            }

            foreach (var next in further)
            {
                pending.Enqueue(next);
            }
        }

        return false;
    }

    /// <summary>The entity with each reference that is refused marked.</summary>
    public EntityModel Marked(EntityModel entity) =>
        entity with
        {
            References = new EquatableArray<ReferenceModel>([
                .. entity.References.Select(x =>
                    x.Kind == ReferenceKind.Ref && Contains(entity, x)
                        ? x with
                        {
                            IsRefused = true,
                        }
                        : x
                ),
            ]),
        };

    // The refused ones among the references that its columns are read through, other than itself.
    private List<(EntityModel Owner, ReferenceModel Reference)> RefusedOnTheWay(
        EntityModel owner,
        ReferenceModel reference
    )
    {
        if (targets.Target(reference) is not { } target)
        {
            return [];
        }

        var parts = reference.HasExplicitKey
            ? reference.KeyParts.Select(x => PartName.MemberOf(x.Part))
            : EntityColumns.KeyMemberNames(target);

        var holders = reference.KeyParts.Select(x => x.SharedWith).OfType<string>();

        return
        [
            .. Named(target, parts)
                .Concat(Named(owner, holders))
                .Where(x => !ReferenceEquals(x.Reference, reference))
                .Where(x => Contains(x.Owner, x.Reference)),
        ];
    }

    private static IEnumerable<(EntityModel Owner, ReferenceModel Reference)> Named(
        EntityModel entity,
        IEnumerable<string> members
    )
    {
        var names = new HashSet<string>(members, System.StringComparer.Ordinal);

        return EntityColumns
            .ToOne(entity)
            .Where(x => names.Contains(x.Name))
            .Select(x => (entity, x));
    }
}
