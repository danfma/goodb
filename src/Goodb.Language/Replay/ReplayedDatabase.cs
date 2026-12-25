using System;
using System.Collections.Generic;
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

    private readonly ReferrerIndex _referrers = new();
    private readonly KeptRecords _kept = new();
    private readonly HashSet<ReplayedEntity> _changed = [];

    private int _order;
    private int _sequence;

    public ReplayedDatabase(NamingConvention convention) => Convention = convention;

    public NamingConvention Convention { get; }

    /// <summary>Whether anything was ever kept, so that there is something to meet.</summary>
    public bool HasKept => _kept.Any;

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
        _kept.RemoveModule(module.Order);
    }

    public void KeepModule(ReplayedModule module, string since)
    {
        module.Become(module.Name, module.Schema, since);
        _kept.SetModule(module.Order, new KeptModule(module.Name, module.Schema, since));
    }

    public void RestoreModule(ReplayedModule module)
    {
        module.Become(module.Name, module.Schema, keptSince: null);
        _kept.RemoveModule(module.Order);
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
            _kept.Relocate(entity);

            moved.Add(
                QualifiedEntityName.From(old, entity.Name),
                new KeptTarget(entity.QualifiedName, entity.Name)
            );
        }

        _kept.Retarget(moved);
    }

    public ReplayedEntity Add(ReplayedModule module, EntityModel model, Touch touch)
    {
        var entity = new ReplayedEntity(++_order, module, model) { Touched = touch };
        module.Entities.Add(model.Name, entity);
        module.Put(entity.Id, model);
        _referrers.Add(entity);
        _changed.Add(entity);

        return entity;
    }

    public void Replace(ReplayedEntity entity, EntityModel model, Touch touch)
    {
        _referrers.Remove(entity);
        entity.Model = model;
        entity.Touched = touch;
        _referrers.Add(entity);
        Place(entity);
        _changed.Add(entity);
    }

    /// <summary>Gives an entity another name, another module or both, and follows it wherever it is named.</summary>
    public void Move(ReplayedEntity entity, ReplayedModule module, string name, Touch touch)
    {
        var old = entity.QualifiedName;
        var oldModule = entity.Module;
        var oldName = entity.Name;
        var referrers = Referrers(oldModule, oldName);

        _referrers.Remove(entity);
        oldModule.Entities.Remove(oldName);

        if (oldModule != module)
        {
            oldModule.Take(entity.Id);
        }

        entity.Module = module;
        entity.Model = entity.Model with { Name = name };
        entity.Touched = touch;
        module.Entities.Add(name, entity);
        _referrers.Add(entity);
        Place(entity);
        _changed.Add(entity);

        if (name != oldName)
        {
            foreach (var referrer in referrers)
            {
                Replace(referrer, Retargeted(referrer.Model, oldName, name), referrer.Touched);
            }
        }
        else
        {
            _changed.UnionWith(referrers);
        }

        _kept.Relocate(entity);
        Retarget(old, new KeptTarget(entity.QualifiedName, name));
    }

    /// <summary>The entities that have a reference to that name in that module.</summary>
    public IReadOnlyList<ReplayedEntity> Referrers(ReplayedModule module, string name) =>
        _referrers.Of(module, name);

    public void Keep(ReplayedEntity entity, List<KeptColumn> references, string since, Touch touch)
    {
        entity.Module.Take(entity.Id);
        entity.Kept = new KeptState(++_order, since, references);
        entity.Touched = touch;
        Place(entity);
        _changed.Add(entity);
        _changed.UnionWith(Referrers(entity.Module, entity.Name));
    }

    public void Restore(ReplayedEntity entity, Touch touch)
    {
        _kept.Withdraw(entity);
        entity.Kept = null;
        entity.Touched = touch;
        Place(entity);
        _changed.Add(entity);
    }

    public void Drop(ReplayedEntity entity)
    {
        var referrers = Referrers(entity.Module, entity.Name);

        _referrers.Remove(entity);
        _kept.Drop(entity);
        entity.Module.Entities.Remove(entity.Name);
        entity.Module.Take(entity.Id);
        entity.IsDropped = true;
        _changed.Add(entity);
        _changed.UnionWith(referrers.Where(x => x != entity));
        Retarget(entity.QualifiedName, new KeptTarget(null, entity.Name));
    }

    /// <summary>The entities that changed and that the rules have not seen since, which they see now.</summary>
    public IReadOnlyList<ReplayedEntity> TakeChanged()
    {
        var changed = _changed.ToList();
        _changed.Clear();

        return changed;
    }

    public KeptColumn? Column(ReplayedEntity entity, string member) => _kept.Column(entity, member);

    /// <summary>Every kept column of the table of the entity, those of its references included when it is kept.</summary>
    public IEnumerable<KeptColumn> ColumnsOf(ReplayedEntity entity) => _kept.ColumnsOf(entity);

    public void AddColumn(ReplayedEntity entity, KeptColumn column, Touch touch)
    {
        _kept.Add(entity, ++_order, column);
        entity.Touched = touch;
        _changed.Add(entity);
    }

    public void ChangeColumn(ReplayedEntity entity, KeptColumn column, Touch touch)
    {
        _kept.Change(entity, column);
        entity.Touched = touch;
        _changed.Add(entity);
    }

    public void RemoveColumn(ReplayedEntity entity, string member, Touch touch)
    {
        _kept.Remove(entity, member);
        entity.Touched = touch;
        _changed.Add(entity);
    }

    /// <summary>Takes the column of a reference that a kept entity drops.</summary>
    public void DropKeptReference(ReplayedEntity entity, string member) =>
        _kept.RemoveReference(entity, member);

    /// <summary>The kept entity whose table is <paramref name="table"/> on either database, other than that one.</summary>
    public ReplayedEntity? KeptHolding(TableRef table, ReplayedEntity? other = null) =>
        _kept.Holding(table, other);

    public TableRef TableOf(ReplayedEntity entity) => TableOf(entity.Module, entity.Model);

    public TableRef TableOf(ReplayedModule module, EntityModel model) =>
        EntityTables.Of(model, SchemaOf(module), Convention);

    public string SchemaOf(ReplayedModule module) =>
        EntityTables.SchemaOf(module.Name, module.Schema, Convention);

    public Touch Touch(LocationInfo location) => new(location, ++_sequence);

    public SchemaState Snapshot()
    {
        var modules = _modules.Where(x => x.KeptSince is null).Select(x => x.Version()).ToArray();
        var columns = _kept.Columns;
        var entities = _kept.Entities;
        var keptModules = _kept.Modules;

        return new SchemaState(
            new OnDemandList<SchemaModel>(() => modules.Select(x => x.Model)),
            new OnDemandList<KeptColumn>(() => columns.Values),
            new OnDemandList<KeptEntity>(() => entities.Values),
            new OnDemandList<KeptModule>(() => keptModules.Values)
        );
    }

    // Puts the entity where its state says: among the live ones of its module, or among the kept.
    private void Place(ReplayedEntity entity)
    {
        if (entity.IsKept)
        {
            _kept.Place(entity, TableOf(entity));
        }
        else
        {
            entity.Module.Put(entity.Id, entity.Model);
        }
    }

    // The declarations of the live entities stay as they are, so only the kept ones are placed again.
    private void MovingTables(ReplayedModule module, Touch touch, Action change)
    {
        change();

        foreach (var entity in module.Entities.Values.Where(x => x.IsKept).OrderBy(x => x.Id))
        {
            Place(entity);
        }

        foreach (var entity in module.Entities.Values)
        {
            entity.Touched = touch;
            _changed.Add(entity);
        }
    }

    private void Retarget(QualifiedEntityName from, KeptTarget to) =>
        _kept.Retarget(new Dictionary<string, KeptTarget>(StringComparer.Ordinal) { [from] = to });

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
