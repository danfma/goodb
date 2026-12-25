using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The schema as the statements replayed so far leave it, which may not be complete in the middle of a migration. It
/// keeps what follows from a change: who refers to whom, where the kept tables are, and what changed since the rules
/// were last applied. It refuses nothing; a caller asks before it changes.
/// </summary>
internal sealed class ReplayedDatabase
{
    private readonly List<ReplayedModule> _modules = [];
    private readonly Dictionary<string, ReplayedModule> _modulesByName = new(
        StringComparer.Ordinal
    );

    // Who has a reference to a name of a module, so that a change there is followed without reading every entity.
    private readonly Dictionary<
        (ReplayedModule Module, string Target),
        HashSet<ReplayedEntity>
    > _referrers = [];

    // The entities with a kept column, the only ones that can refer to another through one.
    private readonly HashSet<ReplayedEntity> _keepers = [];

    private readonly Dictionary<string, HashSet<ReplayedEntity>> _keptTables = new(
        StringComparer.Ordinal
    );

    private ImmutableSortedDictionary<int, KeptColumn> _columns = ImmutableSortedDictionary<
        int,
        KeptColumn
    >.Empty;

    private ImmutableSortedDictionary<int, KeptEntity> _keptEntities = ImmutableSortedDictionary<
        int,
        KeptEntity
    >.Empty;

    private ImmutableSortedDictionary<int, KeptModule> _keptModules = ImmutableSortedDictionary<
        int,
        KeptModule
    >.Empty;

    private int _order;
    private int _sequence;

    public ReplayedDatabase(NamingConvention convention) => Convention = convention;

    public NamingConvention Convention { get; }

    /// <summary>The entities that changed and that the rules have not seen since.</summary>
    public HashSet<ReplayedEntity> Changed { get; } = [];

    /// <summary>Whether anything was ever kept, so that there is something to meet.</summary>
    public bool HasKept => _keepers.Count > 0;

    public IReadOnlyList<ReplayedModule> Modules => _modules;

    /// <summary>What the qualified name of an entity that no longer has it was last through.</summary>
    public Dictionary<string, Trace> Gone { get; } = new(StringComparer.Ordinal);

    public ReplayedModule? Module(string name) =>
        _modulesByName.TryGetValue(name, out var module) ? module : null;

    public void CreateModule(string name, string? schema, string path)
    {
        var module = new ReplayedModule(++_order, name, schema, path);
        _modules.Add(module);
        _modulesByName.Add(name, module);
    }

    public void DropModule(ReplayedModule module)
    {
        _modules.Remove(module);
        _modulesByName.Remove(module.Name);
        _keptModules = _keptModules.Remove(module.Order);
    }

    public void KeepModule(ReplayedModule module, string since)
    {
        module.Become(module.Name, module.Schema, since);
        _keptModules = _keptModules.SetItem(
            module.Order,
            new KeptModule(module.Name, module.Schema, since)
        );
    }

    public void RestoreModule(ReplayedModule module)
    {
        module.Become(module.Name, module.Schema, keptSince: null);
        _keptModules = _keptModules.Remove(module.Order);
    }

    /// <summary>Gives the module the database schema of <c>@schema</c>, or takes it away, and moves its tables.</summary>
    public void SetModuleSchema(ReplayedModule module, string? schema, Touch touch) =>
        MovingTables(module, touch, () => module.Become(module.Name, schema, module.KeptSince));

    public void RenameModule(ReplayedModule module, string name, Touch touch)
    {
        var old = module.Name;

        MovingTables(
            module,
            touch,
            () =>
            {
                _modulesByName.Remove(old);
                _modulesByName.Add(name, module);
                module.Become(name, module.Schema, module.KeptSince);
            }
        );

        // Without anything kept there is nothing that follows.
        if (!HasKept)
        {
            return;
        }

        var moved = new Dictionary<string, KeptTarget>(StringComparer.Ordinal);

        foreach (var entity in module.Entities.Values)
        {
            RenameColumnsOf(entity);
            moved.Add($"{old}.{entity.Name}", new KeptTarget(entity.QualifiedName));
        }

        Retarget(moved);
    }

    public ReplayedEntity Add(ReplayedModule module, EntityModel model, Touch touch)
    {
        var entity = new ReplayedEntity(++_order, module, model) { Touched = touch };
        module.Entities.Add(model.Name, entity);
        module.Put(entity.Id, model);
        Refer(entity, model);
        Changed.Add(entity);

        return entity;
    }

    public void Replace(ReplayedEntity entity, EntityModel model, Touch touch)
    {
        Unfile(entity);
        Unrefer(entity);
        entity.Model = model;
        entity.Touched = touch;
        Refer(entity, model);
        File(entity);
        Changed.Add(entity);
    }

    /// <summary>Gives an entity another name, another module or both, and follows it wherever it is named.</summary>
    public void Move(ReplayedEntity entity, ReplayedModule module, string name, Touch touch)
    {
        var old = entity.QualifiedName;
        var oldModule = entity.Module;
        var oldName = entity.Name;
        var referrers = Referrers(oldModule, oldName);

        Unfile(entity);
        Unrefer(entity);
        oldModule.Entities.Remove(oldName);

        if (oldModule != module)
        {
            oldModule.Take(entity.Id);
        }

        entity.Module = module;
        entity.Model = entity.Model with { Name = name };
        entity.Touched = touch;
        module.Entities.Add(name, entity);
        Refer(entity, entity.Model);
        File(entity);
        Changed.Add(entity);

        if (name != oldName)
        {
            foreach (var referrer in referrers)
            {
                Replace(referrer, Retargeted(referrer.Model, oldName, name), referrer.Touched);
            }
        }
        else
        {
            Changed.UnionWith(referrers);
        }

        RenameColumnsOf(entity);
        Retarget(
            new Dictionary<string, KeptTarget>(StringComparer.Ordinal)
            {
                [old] = new KeptTarget(entity.QualifiedName),
            }
        );
    }

    /// <summary>The entities that have a reference to that name in that module.</summary>
    public IReadOnlyList<ReplayedEntity> Referrers(ReplayedModule module, string name) =>
        _referrers.TryGetValue((module, name), out var found) ? [.. found.OrderBy(x => x.Id)] : [];

    public void Keep(ReplayedEntity entity, List<KeptColumn> references, string since, Touch touch)
    {
        entity.Module.Take(entity.Id);
        _keepers.Add(entity);
        entity.KeptSince = since;
        entity.Kept = (++_order, references);
        entity.Touched = touch;
        File(entity);
        Changed.Add(entity);
        Changed.UnionWith(Referrers(entity.Module, entity.Name));
    }

    public void Restore(ReplayedEntity entity, Touch touch)
    {
        Unfile(entity);
        _keptEntities = _keptEntities.Remove(entity.Kept!.Value.Order);
        entity.Kept = null;
        entity.KeptSince = null;
        entity.DroppedTargets.Clear();
        entity.Touched = touch;
        File(entity);
        Changed.Add(entity);
    }

    public void Drop(ReplayedEntity entity)
    {
        var referrers = Referrers(entity.Module, entity.Name);

        Unfile(entity);
        Unrefer(entity);

        if (entity.Kept is { } kept)
        {
            _keptEntities = _keptEntities.Remove(kept.Order);
        }

        foreach (var column in entity.KeptMembers.Values)
        {
            _columns = _columns.Remove(column);
        }

        entity.Module.Entities.Remove(entity.Name);
        entity.Module.Take(entity.Id);
        _keepers.Remove(entity);
        entity.IsDropped = true;
        Changed.Add(entity);
        Changed.UnionWith(referrers.Where(x => x != entity));
        Retarget(
            new Dictionary<string, KeptTarget>(StringComparer.Ordinal)
            {
                [entity.QualifiedName] = new KeptTarget(null),
            }
        );
    }

    public KeptColumn? Column(ReplayedEntity entity, string member) =>
        entity.KeptMembers.TryGetValue(member, out var order) ? _columns[order] : null;

    /// <summary>Every kept column of the table of the entity, those of its references included when it is kept.</summary>
    public IEnumerable<KeptColumn> ColumnsOf(ReplayedEntity entity) =>
        entity
            .KeptMembers.Values.OrderBy(x => x)
            .Select(x => _columns[x])
            .Concat(entity.Kept?.References ?? []);

    public void AddColumn(ReplayedEntity entity, KeptColumn column, Touch touch)
    {
        var order = ++_order;
        _columns = _columns.Add(order, column);
        entity.KeptMembers.Add(column.Member, order);
        _keepers.Add(entity);
        entity.Touched = touch;
        Changed.Add(entity);
    }

    public void ChangeColumn(ReplayedEntity entity, KeptColumn column, Touch touch)
    {
        _columns = _columns.SetItem(entity.KeptMembers[column.Member], column);
        entity.Touched = touch;
        Changed.Add(entity);
    }

    public void RemoveColumn(ReplayedEntity entity, string member, Touch touch)
    {
        _columns = _columns.Remove(entity.KeptMembers[member]);
        entity.KeptMembers.Remove(member);
        entity.DroppedTargets.Remove(member);
        entity.Touched = touch;
        Changed.Add(entity);
    }

    /// <summary>The kept entity whose table is <paramref name="table"/> on either database, other than that one.</summary>
    public ReplayedEntity? KeptHolding(TableRef table, ReplayedEntity? other = null) =>
        TableKeys
            .Of(table)
            .SelectMany(x =>
                _keptTables.TryGetValue(x, out var found)
                    ? found
                    : Enumerable.Empty<ReplayedEntity>()
            )
            .FirstOrDefault(x => x != other);

    public TableRef TableOf(ReplayedEntity entity) => TableOf(entity.Module, entity.Model);

    public TableRef TableOf(ReplayedModule module, EntityModel model) =>
        EntityTables.Of(model, SchemaOf(module), Convention);

    public string SchemaOf(ReplayedModule module) =>
        module.Schema ?? NamingConventions.Resolve(module.Name, null, Convention);

    public Touch Touch(LocationInfo location) => new(location, ++_sequence);

    public SchemaState Snapshot()
    {
        var modules = _modules.Where(x => x.KeptSince is null).Select(x => x.Version()).ToArray();
        var columns = _columns;
        var entities = _keptEntities;
        var keptModules = _keptModules;

        return new SchemaState(
            new OnDemandList<SchemaModel>(() => modules.Select(x => x.Model)),
            new OnDemandList<KeptColumn>(() => columns.Values),
            new OnDemandList<KeptEntity>(() => entities.Values),
            new OnDemandList<KeptModule>(() => keptModules.Values)
        );
    }

    // Puts the entity where its state says: among the live ones of its module, or among the kept.
    private void File(ReplayedEntity entity)
    {
        if (entity.Kept is not { } kept)
        {
            entity.Module.Put(entity.Id, entity.Model);

            return;
        }

        _keptEntities = _keptEntities.SetItem(
            kept.Order,
            new KeptEntity(
                entity.Module.Name,
                entity.Model,
                kept.References.ToArray(),
                entity.KeptSince!
            )
        );

        foreach (var key in TableKeys.Of(TableOf(entity)))
        {
            if (!_keptTables.TryGetValue(key, out var holders))
            {
                holders = [];
                _keptTables.Add(key, holders);
            }

            holders.Add(entity);
        }
    }

    // Before what says where a kept table is changes.
    private void Unfile(ReplayedEntity entity)
    {
        if (entity.Kept is null)
        {
            return;
        }

        foreach (var key in TableKeys.Of(TableOf(entity)))
        {
            if (_keptTables.TryGetValue(key, out var holders))
            {
                holders.Remove(entity);
            }
        }
    }

    // The declarations of the live entities stay as they are, so only the kept ones are filed again.
    private void MovingTables(ReplayedModule module, Touch touch, Action change)
    {
        var kept = module.Entities.Values.Where(x => x.IsKept).OrderBy(x => x.Id).ToList();

        foreach (var entity in kept)
        {
            Unfile(entity);
        }

        change();

        foreach (var entity in kept)
        {
            File(entity);
        }

        foreach (var entity in module.Entities.Values)
        {
            entity.Touched = touch;
            Changed.Add(entity);
        }
    }

    private void Refer(ReplayedEntity entity, EntityModel model)
    {
        foreach (var reference in model.References)
        {
            var key = (entity.Module, reference.TargetEntity);

            if (!_referrers.TryGetValue(key, out var found))
            {
                found = [];
                _referrers.Add(key, found);
            }

            found.Add(entity);
        }
    }

    private void Unrefer(ReplayedEntity entity)
    {
        foreach (var reference in entity.Model.References)
        {
            if (_referrers.TryGetValue((entity.Module, reference.TargetEntity), out var found))
            {
                found.Remove(entity);
            }
        }
    }

    // After a rename or a move, the kept columns of the entity say where they are.
    private void RenameColumnsOf(ReplayedEntity entity)
    {
        var (module, name) = (entity.Module.Name, entity.Name);

        foreach (var order in entity.KeptMembers.Values)
        {
            _columns = _columns.SetItem(
                order,
                _columns[order] with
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

            File(entity);
        }
    }

    // What kept columns referred to follows its target; once it is dropped they remember only that it is gone. All
    // that move at once are given together, for one walk over what is kept.
    private void Retarget(IReadOnlyDictionary<string, KeptTarget> moved)
    {
        foreach (var entity in _keepers.OrderBy(x => x.Id))
        {
            RetargetColumnsOf(entity, moved);
        }
    }

    private void RetargetColumnsOf(
        ReplayedEntity entity,
        IReadOnlyDictionary<string, KeptTarget> moved
    )
    {
        foreach (var held in entity.KeptMembers.ToList())
        {
            var (member, order) = (held.Key, held.Value);
            var column = _columns[order];

            if (column.Target?.Entity is { } from && moved.TryGetValue(from, out var target))
            {
                _columns = _columns.SetItem(order, column with { Target = target });
                Note(entity, member, from, target);
            }
        }

        if (entity.Kept is not { } kept)
        {
            return;
        }

        var isChanged = false;

        for (var i = 0; i < kept.References.Count; i++)
        {
            var reference = kept.References[i];

            if (reference.Target?.Entity is { } from && moved.TryGetValue(from, out var target))
            {
                kept.References[i] = reference with { Target = target };
                Note(entity, reference.Member, from, target);
                isChanged = true;
            }
        }

        if (isChanged)
        {
            File(entity);
        }
    }

    // A target that is dropped is told by its name, without its module.
    private static void Note(ReplayedEntity entity, string member, string from, KeptTarget target)
    {
        if (target.Entity is null)
        {
            entity.DroppedTargets[member] = from.Substring(from.LastIndexOf('.') + 1);
        }
    }

    private static EntityModel Retargeted(EntityModel model, string from, string to) =>
        model with
        {
            References = new EquatableArray<ReferenceModel>([
                .. model.References.Select(x =>
                    x.TargetEntity == from ? x with { TargetEntity = to } : x
                ),
            ]),
        };
}
