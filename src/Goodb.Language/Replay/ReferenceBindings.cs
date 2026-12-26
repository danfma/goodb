using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>Which entity each reference member means, to who only asks.</summary>
internal interface IReferenceBindings
{
    ReplayedEntity? TargetOf(ReplayedEntity owner, string member);

    /// <summary>
    /// The entities that the columns of the references of an entity are read from: the targets, and those of the
    /// references that are parts of their keys, all the way down.
    /// </summary>
    IReadOnlyList<ReplayedEntity> Reached(ReplayedEntity owner);

    /// <summary>
    /// What the columns of an entity as written are read from: its own declaration and every entity it reaches. A
    /// reference that is not bound yet means the entity of its name in the module of the owner.
    /// </summary>
    ReferenceTargets TargetsOf(ReplayedEntity owner, EntityModel model);

    /// <summary>The members that mean that entity, in the order their entities were created.</summary>
    IReadOnlyList<(ReplayedEntity Owner, string Member)> Of(ReplayedEntity target);
}

/// <summary>
/// Which entity each reference member means. A name is read once, when the member is declared or else when an entity of
/// that name first shows up in the module of its owner; from then on the reference stays with that entity, whatever it
/// is called and wherever either of them goes.
/// </summary>
internal sealed class ReferenceBindings : IReferenceBindings
{
    private readonly Dictionary<ReplayedEntity, Dictionary<string, ReplayedEntity>> _targets = [];

    private readonly Dictionary<
        ReplayedEntity,
        HashSet<(ReplayedEntity Owner, string Member)>
    > _referrers = [];

    // The owners that wait for an entity of a name to show up in a module.
    private readonly Dictionary<
        (ReplayedModule Module, string Name),
        HashSet<ReplayedEntity>
    > _waiting = [];

    /// <summary>
    /// The same bindings by the ids of both ends. It is persistent, so that each state holds its own at the cost of what
    /// changed.
    /// </summary>
    public ImmutableDictionary<(int Owner, string Member), int> ById { get; private set; } =
        ImmutableDictionary<(int Owner, string Member), int>.Empty;

    public ReplayedEntity? TargetOf(ReplayedEntity owner, string member) =>
        _targets.TryGetValue(owner, out var targets) && targets.TryGetValue(member, out var target)
            ? target
            : null;

    public IReadOnlyList<ReplayedEntity> Reached(ReplayedEntity owner)
    {
        var reached = new List<ReplayedEntity>();
        var pending = new Queue<ReplayedEntity>();

        Enqueue(owner, EntityColumns.ToOne(owner.Model));

        while (pending.Count > 0)
        {
            var target = pending.Dequeue();

            if (reached.Contains(target))
            {
                continue;
            }

            reached.Add(target);
            var key = EntityColumns.KeyMemberNames(target.Model);
            Enqueue(target, EntityColumns.ToOne(target.Model).Where(x => key.Contains(x.Name)));
        }

        return reached;

        void Enqueue(ReplayedEntity from, IEnumerable<ReferenceModel> references)
        {
            foreach (var reference in references)
            {
                if (TargetOf(from, reference.Name) is { } target)
                {
                    pending.Enqueue(target);
                }
            }
        }
    }

    public ReferenceTargets TargetsOf(ReplayedEntity owner, EntityModel model)
    {
        var declared = new List<EntityModel> { model };
        var reached = new HashSet<ReplayedEntity>();
        var pending = new Queue<ReplayedEntity>();

        foreach (var reference in EntityColumns.ToOne(model))
        {
            var bound = TargetOf(owner, reference.Name);

            if (bound?.Name == reference.TargetEntity)
            {
                pending.Enqueue(bound);
            }
            else if (owner.Module.Entities.TryGetValue(reference.TargetEntity, out var named))
            {
                pending.Enqueue(named);
            }
        }

        while (pending.Count > 0)
        {
            var target = pending.Dequeue();

            // The owner stands as it is written, which a reference to itself reads.
            if (target == owner || !reached.Add(target))
            {
                continue;
            }

            declared.Add(target.Model);
            var key = EntityColumns.KeyMemberNames(target.Model);

            foreach (var part in EntityColumns.ToOne(target.Model))
            {
                if (key.Contains(part.Name) && TargetOf(target, part.Name) is { } next)
                {
                    pending.Enqueue(next);
                }
            }
        }

        return ReferenceTargets.Of(declared);
    }

    public IReadOnlyList<(ReplayedEntity Owner, string Member)> Of(ReplayedEntity target) =>
        _referrers.TryGetValue(target, out var found)
            ?
            [
                .. found
                    .OrderBy(x => x.Owner.Id)
                    .ThenBy(x => x.Member, System.StringComparer.Ordinal),
            ]
            : [];

    /// <summary>
    /// Brings the bindings of an entity up to what it declares now: a member that is gone, or that is written with
    /// another name than that of its target, lets go of it, and one without a target takes the entity of its name.
    /// </summary>
    public void Follow(ReplayedEntity owner)
    {
        var references = owner.Model.References.ToDictionary(x => x.Name, x => x.TargetEntity);

        if (_targets.TryGetValue(owner, out var targets))
        {
            foreach (var bound in targets.ToList())
            {
                if (!references.TryGetValue(bound.Key, out var name) || name != bound.Value.Name)
                {
                    Release(owner, bound.Key);
                }
            }
        }

        foreach (var reference in references)
        {
            if (TargetOf(owner, reference.Key) is not null)
            {
                continue;
            }

            if (owner.Module.Entities.TryGetValue(reference.Value, out var target))
            {
                Bind(owner, reference.Key, target);
            }
            else
            {
                Wait(owner, reference.Value);
            }
        }
    }

    /// <summary>Gives their target to those that waited for an entity of this name in its module.</summary>
    public void Arrived(ReplayedEntity entity)
    {
        var key = (entity.Module, entity.Name);

        if (!_waiting.TryGetValue(key, out var owners))
        {
            return;
        }

        _waiting.Remove(key);

        foreach (var owner in owners.Where(x => !x.IsDropped).OrderBy(x => x.Id))
        {
            Follow(owner);
        }
    }

    public void Bind(ReplayedEntity owner, string member, ReplayedEntity target)
    {
        Release(owner, member);

        if (!_targets.TryGetValue(owner, out var targets))
        {
            targets = new Dictionary<string, ReplayedEntity>(System.StringComparer.Ordinal);
            _targets.Add(owner, targets);
        }

        targets.Add(member, target);
        ById = ById.SetItem((owner.Id, member), target.Id);

        if (!_referrers.TryGetValue(target, out var referrers))
        {
            referrers = [];
            _referrers.Add(target, referrers);
        }

        referrers.Add((owner, member));
    }

    public void Release(ReplayedEntity owner, string member)
    {
        if (TargetOf(owner, member) is not { } target)
        {
            return;
        }

        _targets[owner].Remove(member);
        ById = ById.Remove((owner.Id, member));
        _referrers[target].Remove((owner, member));
    }

    /// <summary>Lets go of every target of an entity that is dropped.</summary>
    public void ReleaseAll(ReplayedEntity owner)
    {
        if (!_targets.TryGetValue(owner, out var targets))
        {
            return;
        }

        foreach (var member in targets.Keys.ToList())
        {
            Release(owner, member);
        }

        _targets.Remove(owner);
    }

    /// <summary>Before a member takes another name: what it means goes with it.</summary>
    public void Rename(ReplayedEntity owner, string from, string to)
    {
        if (TargetOf(owner, from) is { } target)
        {
            Release(owner, from);
            Bind(owner, to, target);
        }
    }

    private void Wait(ReplayedEntity owner, string name)
    {
        var key = (owner.Module, name);

        if (!_waiting.TryGetValue(key, out var owners))
        {
            owners = [];
            _waiting.Add(key, owners);
        }

        owners.Add(owner);
    }
}
