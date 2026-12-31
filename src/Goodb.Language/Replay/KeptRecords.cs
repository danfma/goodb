using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// What a <see cref="ReplayedDatabase"/> keeps: the columns, entities and modules that left the schema. It is persistent,
/// so that each state holds its own at the cost of what changed.
/// </summary>
internal sealed class KeptRecords
{
    // The entities with something kept, the only ones that can refer to another through a column.
    private readonly HashSet<ReplayedEntity> _keepers = [];

    // Whether a reference to a key of several was ever kept: until then no part of a key is followed.
    private bool _hasKeptKeys;

    public ImmutableSortedDictionary<int, KeptColumn> Columns { get; private set; } =
        ImmutableSortedDictionary<int, KeptColumn>.Empty;

    public ImmutableSortedDictionary<int, KeptEntity> Entities { get; private set; } =
        ImmutableSortedDictionary<int, KeptEntity>.Empty;

    public ImmutableSortedDictionary<int, KeptModule> Modules { get; private set; } =
        ImmutableSortedDictionary<int, KeptModule>.Empty;

    /// <summary>Whether anything was ever kept, so that there is something to meet.</summary>
    public bool Any => _keepers.Count > 0;

    public void SetModule(int order, KeptModule module) => Modules = Modules.SetItem(order, module);

    public void RemoveModule(int order) => Modules = Modules.Remove(order);

    public KeptColumn? Column(ReplayedEntity entity, string member) =>
        entity.KeptMembers.TryGetValue(member, out var order) ? Columns[order] : null;

    /// <summary>Every kept column of the table of the entity, those of its references included when it is kept.</summary>
    public IEnumerable<KeptColumn> ColumnsOf(ReplayedEntity entity) =>
        entity
            .KeptMembers.Values.OrderBy(x => x)
            .Select(x => Columns[x])
            .Concat(entity.Kept?.References ?? []);

    public void Add(ReplayedEntity entity, int order, KeptColumn column)
    {
        Columns = Columns.Add(order, column);
        entity.KeptMembers.Add(column.Member, order);
        _keepers.Add(entity);
        _hasKeptKeys |= column.IsOfAKey;
    }

    public void Change(ReplayedEntity entity, KeptColumn column)
    {
        if (entity.KeptMembers.TryGetValue(column.Member, out var order))
        {
            Columns = Columns.SetItem(order, column);
        }
        else if (entity.Kept is { } kept)
        {
            kept.References[kept.References.FindIndex(x => x.Member == column.Member)] = column;
            Record(entity);
        }
    }

    public void Remove(ReplayedEntity entity, string member)
    {
        Columns = Columns.Remove(entity.KeptMembers[member]);
        entity.KeptMembers.Remove(member);
    }

    /// <summary>Takes the column of a reference that a kept entity drops.</summary>
    public void RemoveReference(ReplayedEntity entity, string member)
    {
        if (entity.Kept is not null)
        {
            entity.Kept.References.RemoveAll(x => x.Member == member);
            entity.Kept.Shared.Remove(member);
            Record(entity);
        }
    }

    /// <summary>Records a kept entity as it is now.</summary>
    public void Place(ReplayedEntity entity)
    {
        _keepers.Add(entity);
        _hasKeptKeys |= entity.Kept!.References.Any(x => x.IsOfAKey);
        Record(entity);
    }

    /// <summary>Before the entity is live again, or gone.</summary>
    public void Withdraw(ReplayedEntity entity)
    {
        if (entity.Kept is not { } kept)
        {
            return;
        }

        Entities = Entities.Remove(kept.Order);
    }

    /// <summary>Takes away all that was kept of an entity that is dropped.</summary>
    public void Drop(ReplayedEntity entity)
    {
        Withdraw(entity);

        foreach (var column in entity.KeptMembers.Values)
        {
            Columns = Columns.Remove(column);
        }

        _keepers.Remove(entity);
    }

    /// <summary>After a rename or a move, the kept columns of the entity say where they are.</summary>
    public void Relocate(ReplayedEntity entity)
    {
        var (module, name) = (entity.Module.Name, entity.Name);

        foreach (var order in entity.KeptMembers.Values)
        {
            Columns = Columns.SetItem(
                order,
                Columns[order] with
                {
                    Module = module,
                    Entity = name,
                }
            );
        }

        if (entity.Kept is { } kept)
        {
            for (var i = 0; i < kept.References.Count; i++)
            {
                kept.References[i] = kept.References[i] with { Module = module, Entity = name };
            }

            Record(entity);
        }
    }

    // What kept columns referred to follows its target; once it is dropped they remember only its name. All that
    // move at once are given together, by their old qualified names, for one walk over what is kept.
    public void Retarget(IReadOnlyDictionary<QualifiedEntityName, KeptTarget> moved)
    {
        ChangeColumns(x => Followed(x, moved) is { } target ? x with { Target = target } : null);

        foreach (var entity in _keepers.OrderBy(x => x.Id))
        {
            RetargetShared(entity, moved);
        }
    }

    private void RetargetShared(
        ReplayedEntity entity,
        IReadOnlyDictionary<QualifiedEntityName, KeptTarget> moved
    )
    {
        if (entity.Kept is not { } kept)
        {
            return;
        }

        var isChanged = false;

        foreach (var pair in kept.Shared.ToList())
        {
            if (
                pair.Value.Target.Entity is { } name
                && moved.TryGetValue(QualifiedEntityName.Parse(name), out var target)
            )
            {
                kept.Shared[pair.Key] = pair.Value with { Target = target };
                isChanged = true;
            }
        }

        if (isChanged)
        {
            Record(entity);
        }
    }

    /// <summary>The entities, by their qualified names, whose key of several parts something kept holds.</summary>
    public IReadOnlyList<QualifiedEntityName> CompositeTargets() =>
        _hasKeptKeys
            ?
            [
                .. _keepers
                    .SelectMany(ColumnsOf)
                    .Where(x => x.IsOfAKey)
                    .Select(x => x.Target?.Entity)
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal)
                    .Select(QualifiedEntityName.Parse),
            ]
            : [];

    /// <summary>
    /// After a member took another name, or none because it was dropped, the parts of keys that are read through it say
    /// so.
    /// </summary>
    public void RenameMember(KeyMember from, string to)
    {
        if (_hasKeptKeys)
        {
            ChangeColumns(x => x.IsOfAKey ? x.With(part => part.WithMember(from, to)) : null);
        }
    }

    /// <summary>
    /// After a member of what a reference of a kept entity refers to took another name. The columns stay as they were, and
    /// what names a part of the reference finds them by the name that the part has now.
    /// </summary>
    public void RenamePart(ReplayedEntity entity, string reference, string from, string to)
    {
        if (entity.Kept is not { } kept)
        {
            return;
        }

        var at = kept.References.FindIndex(x => x.Member == reference);

        if (at >= 0)
        {
            kept.References[at] = kept.References[at] with
            {
                Held = Renamed(kept.References[at].Held),
            };
        }

        if (kept.Shared.TryGetValue(reference, out var shared))
        {
            kept.Shared[reference] = shared with { Columns = Renamed(shared.Columns) };
        }

        Record(entity);

        ReferenceColumn[] Renamed(IReadOnlyList<ReferenceColumn> columns) =>
            [.. columns.Select(x => x.WithPartRenamed(from, to))];
    }

    /// <summary>Gives the parts of keys the names that they have, by the entity whose key it is.</summary>
    public void NameKeyParts(
        IReadOnlyDictionary<
            QualifiedEntityName,
            IReadOnlyDictionary<EquatableArray<KeyMember>, KeyPartName>
        > names
    ) =>
        ChangeColumns(x =>
            x.IsOfAKey && Followed(x, names) is { } parts ? x.With(part => part.Named(parts)) : null
        );

    /// <summary>Changes the kept columns for which <paramref name="change"/> gives others than they are.</summary>
    public void ChangeColumns(Func<KeptColumn, KeptColumn?> change)
    {
        foreach (var entity in _keepers.OrderBy(x => x.Id))
        {
            ChangeColumnsOf(entity, change);
        }
    }

    private void ChangeColumnsOf(ReplayedEntity entity, Func<KeptColumn, KeptColumn?> change)
    {
        foreach (var order in entity.KeptMembers.Values.ToList())
        {
            if (change(Columns[order]) is { } changed && changed != Columns[order])
            {
                Columns = Columns.SetItem(order, changed);
            }
        }

        if (entity.Kept is not { } kept)
        {
            return;
        }

        var isChanged = false;

        for (var i = 0; i < kept.References.Count; i++)
        {
            if (change(kept.References[i]) is { } changed && changed != kept.References[i])
            {
                kept.References[i] = changed;
                isChanged = true;
            }
        }

        if (isChanged)
        {
            Record(entity);
        }
    }

    private void Record(ReplayedEntity entity) =>
        Entities = Entities.SetItem(
            entity.Kept!.Order,
            new KeptEntity(
                entity.Module.Name,
                entity.Model,
                entity.Kept.References.ToArray(),
                entity.Kept.Since,
                entity.Id
            )
            {
                // A copy, as the state that is recorded stays as it is.
                Shared = new Dictionary<string, SharedReferenceKept>(entity.Kept.Shared),
            }
        );

    // What is given for the target of a kept column, when it is among those that changed.
    private static T? Followed<T>(
        KeptColumn column,
        IReadOnlyDictionary<QualifiedEntityName, T> changed
    )
        where T : class =>
        column.Target?.Entity is { } name
        && changed.TryGetValue(QualifiedEntityName.Parse(name), out var next)
            ? next
            : null;
}
