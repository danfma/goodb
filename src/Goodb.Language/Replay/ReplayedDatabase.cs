using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Composition;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Views;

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

    private readonly ReferenceBindings _references;
    private readonly TableIndex _tables;

    // Those whose table may not be the one that the index has, which is brought up to date once it is asked. A module
    // that moves changes the table of each of its entities, and most migrations never ask.
    private readonly HashSet<ReplayedEntity> _unindexed = [];
    private readonly KeptRecords _kept = new();
    private readonly HashSet<ReplayedEntity> _changed = [];
    private readonly IndexPartColumns _partColumns;

    // What may have come to another database schema since it was last asked for.
    private readonly HashSet<ReplayedModule> _placedModules = [];
    private readonly HashSet<ReplayedEntity> _placedEntities = [];

    // The session values as each module reads them, until one of them or the name of a module changes.
    private readonly Dictionary<ReplayedModule, IReadOnlyList<SessionValueModel>> _seenSessions =
    [];

    // Whether any default or index ever named the module of its function (072), or a policy or default that of a value of the
    // session (123).
    private bool _hasCallsAcross;

    private int _order;
    private int _sequence;

    // Immutable, so that a snapshot keeps what it saw. In the order of the names, whatever the order of the statements.
    private ImmutableSortedDictionary<string, ReplayedExtension> _extensions =
        ImmutableSortedDictionary.Create<string, ReplayedExtension>(StringComparer.Ordinal);

    public ReplayedDatabase(
        NamingConvention convention,
        TargetDatabase target = TargetDatabase.Every
    )
    {
        Convention = convention;
        Target = target;
        _tables = new TableIndex(target);
        _references = new ReferenceBindings(Module);
        _partColumns = new IndexPartColumns(_references, convention);
    }

    public NamingConvention Convention { get; }

    /// <summary>Where the schema has to run (077).</summary>
    public TargetDatabase Target { get; }

    /// <summary>Whether anything was ever kept, so that there is something to meet.</summary>
    public bool HasKept => _kept.Any;

    public IReadOnlyList<ReplayedModule> Modules => _modules;

    /// <summary>Which entity each reference means.</summary>
    public IReferenceBindings References => _references;

    /// <summary>What the qualified name of an entity that no longer has it was last through.</summary>
    public Dictionary<QualifiedEntityName, Trace> Gone { get; } = [];

    /// <summary>The extension of that name, live or kept.</summary>
    public ReplayedExtension? Extension(string name) =>
        _extensions.TryGetValue(name, out var extension) ? extension : null;

    public void SetExtension(ReplayedExtension extension) =>
        _extensions = _extensions.SetItem(extension.Name, extension);

    public void RemoveExtension(string name) => _extensions = _extensions.Remove(name);

    public ReplayedEntity? Find(QualifiedEntityName name) =>
        Module(name.Module) is { } module
        && module.Entities.TryGetValue(name.Entity, out var entity)
            ? entity
            : null;

    public ReplayedModule? Module(string name) =>
        _modulesByName.TryGetValue(name, out var module) ? module : null;

    public void CreateModule(string name, string? schema, string path)
    {
        var module = new ReplayedModule(++_order, name, schema, path);
        _modules.Add(module);
        _modulesByName.Add(name, module);
        _placedModules.Add(module);
    }

    /// <summary>The session values that an entity of the module may read (123), those of kept modules included.</summary>
    public IReadOnlyList<SessionValueModel> SessionsSeenBy(ReplayedModule module)
    {
        if (_seenSessions.TryGetValue(module, out var seen))
        {
            return seen;
        }

        var found = SeenSessions.From(
            module.Name,
            _modules.Select(x => (x.Name, x.SessionValues.AsEnumerable()))
        );

        _seenSessions.Add(module, found);

        return found;
    }

    public void PutSession(ReplayedModule module, ReplayedSession session)
    {
        module.Put(session);
        SeeSessionsAnew();
    }

    public void ForgetSession(ReplayedModule module, string session)
    {
        module.Forget(session);
        SeeSessionsAnew();
    }

    /// <summary>The first entity, live or kept and of any module, that reads the session value of that one.</summary>
    public ReplayedEntity? ReaderOf(ReplayedModule module, string session)
    {
        var value = SessionName.InModule(module.Name, session);

        return _modules
            .SelectMany(x => x.Entities.Values)
            .OrderBy(x => x.Id)
            .FirstOrDefault(x => SessionsReadBy(x).Contains(value));
    }

    /// <summary>
    /// The first entity of another module, among those asked about, that reads a session value of that one, with the value.
    /// </summary>
    public (ReplayedEntity Entity, SessionName Value)? ReaderOfAny(
        ReplayedModule module,
        Func<ReplayedEntity, bool> isAsked
    ) =>
        _modules
            .Where(x => x != module)
            .SelectMany(x => x.Entities.Values)
            .Where(isAsked)
            .OrderBy(x => x.Id)
            .SelectMany(x => SessionsReadBy(x), (x, value) => (Entity: x, Value: value))
            .Where(x => x.Value.Module == module.Name)
            .Select(x => ((ReplayedEntity, SessionName)?)x)
            .FirstOrDefault();

    private void SeeSessionsAnew()
    {
        _seenSessions.Clear();

        foreach (var module in _modules)
        {
            module.SeeOtherSessions();
        }
    }

    public void DropModule(ReplayedModule module)
    {
        _modules.Remove(module);
        SeeSessionsAnew();
        _modulesByName.Remove(module.Name);
        _kept.RemoveModule(module.Order);
    }

    public void KeepModule(ReplayedModule module, string since)
    {
        module.Become(module.Name, module.Schema, since);

        _kept.SetModule(
            module.Order,
            new KeptModule(module.Name, module.Schema, since)
            {
                Sessions = new EquatableArray<SessionValueModel>([.. module.SessionValues]),
                Functions = new EquatableArray<DatabaseFunction>([.. module.Functions]),
            }
        );
    }

    public void RestoreModule(ReplayedModule module)
    {
        module.Become(module.Name, module.Schema, keptSince: null);
        _kept.RemoveModule(module.Order);
        _placedModules.Add(module);
    }

    /// <summary>Gives the module the database schema of <c>@schema</c>, or takes it away, and moves its tables.</summary>
    public void SetModuleSchema(ReplayedModule module, string? schema, Touch touch) =>
        MovingTables(module, touch, () => module.Become(module.Name, schema, module.KeptSince));

    /// <summary>The functions that the defaults of the module may call, as they are now.</summary>
    public DeclaredFunctions FunctionsSeenBy(ReplayedModule module) =>
        new(module.Name, (owner, name) => Module(owner)?.Function(name));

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
                SeeSessionsAnew();
            }
        );

        WriteAnew(module);

        // Without anything kept there is nothing more that follows.
        if (!HasKept)
        {
            FollowCalls(old, module);

            return;
        }

        var moved = new Dictionary<QualifiedEntityName, KeptTarget>();

        foreach (var entity in module.Entities.Values)
        {
            _kept.Relocate(entity);

            moved.Add(
                QualifiedEntityName.From(old, entity.Name),
                new KeptTarget(entity.QualifiedName, entity.Name)
            );
        }

        _kept.Retarget(moved);
        FollowCalls(old, module);
    }

    /// <summary>
    /// The calls of the function of <paramref name="module"/> that the tables of every module hold (072, 101): in the
    /// default of a member, or of a column that stays of one that left, and in an index.
    /// </summary>
    public IEnumerable<FunctionCall> CallersOf(ReplayedModule module, string function) =>
        _modules
            .SelectMany(x => x.Entities.Values)
            .OrderBy(x => x.Id)
            .SelectMany(x =>
                // An entity of another module is named with it.
                CallsOf(x, x.Module == module ? x.Name : x.QualifiedName.ToString())
            )
            .Where(x => x.Module == module.Name && x.Function == function);

    /// <summary>
    /// The first view (099) that calls the function of <paramref name="module"/>, as a message names it: with its module where
    /// that is another one. Null when none does.
    /// </summary>
    public string? ViewCalling(ReplayedModule module, string function) =>
        _modules
            .SelectMany(x => x.Views.Select(view => (Module: x, View: view)))
            .Where(x =>
                ViewCalls
                    .Of(x.View, x.Module.Name, name => x.Module.Function(name) is not null)
                    .Contains(new ViewCall(module.Name, function))
            )
            .Select(x => x.Module == module ? x.View.Name : $"{x.Module.Name}.{x.View.Name}")
            .FirstOrDefault();

    /// <summary>The calls of functions of the database that the table of an entity holds.</summary>
    /// <param name="entity">The entity, live or kept.</param>
    /// <param name="owner">How a message names it.</param>
    public IEnumerable<FunctionCall> CallsOf(ReplayedEntity entity, string owner)
    {
        foreach (var member in FilledMembersOf(entity))
        {
            if (member.Default is { Function: { } called } value)
            {
                yield return new FunctionCall(
                    entity,
                    owner,
                    member.Name,
                    value.FunctionModule(entity.Module.Name),
                    called,
                    "a default",
                    x => DefaultCall.Of(member, x).Problem
                );
            }
        }

        foreach (var member in entity.Model.Properties)
        {
            foreach (var call in member.Kept?.Calls.Where(x => x.IsOfTheDatabase) ?? [])
            {
                yield return new FunctionCall(
                    entity,
                    owner,
                    member.Name,
                    call.Library ?? entity.Module.Name,
                    call.Name,
                    "a kept column",
                    x =>
                        KeptColumnRules.ProblemOf(
                            entity.Model,
                            member,
                            x,
                            References.TargetsOf(entity, entity.Model),
                            Convention,
                            Target
                        )
                );
            }
        }

        foreach (var index in entity.Model.Indexes)
        {
            foreach (var member in index.Members)
            {
                foreach (var call in member.Calls.Where(x => x.IsOfTheDatabase))
                {
                    yield return new FunctionCall(
                        entity,
                        owner,
                        member.Name,
                        call.Library ?? entity.Module.Name,
                        call.Name,
                        "an index",
                        x =>
                            IndexCallRules.ProblemOf(
                                entity.Model,
                                index,
                                member,
                                x,
                                References.TargetsOf(entity, entity.Model),
                                Convention,
                                Target
                            )
                    );
                }
            }
        }
    }

    // The defaults and the indexes that call a function of the module name it anew (072, 101); those of its own entities
    // name none.
    private void FollowCalls(string old, ReplayedModule module)
    {
        // Most schemas have none, and pay nothing for them at each rename.
        if (!_hasCallsAcross)
        {
            return;
        }

        foreach (var entity in _modules.SelectMany(x => x.Entities.Values).OrderBy(x => x.Id))
        {
            if (
                !entity.Model.Properties.Any(x =>
                    Calls(x.Default, old) || x.Kept?.Calls.Any(y => y.Library == old) == true
                )
                && !SessionReads.Of(entity.Model).Any(x => x.Module == old)
                && !entity
                    .Model.Indexes.SelectMany(x => x.Members)
                    .SelectMany(x => x.Calls)
                    .Any(x => x.Library == old)
            )
            {
                continue;
            }

            var model = SessionsOfEntity.Renamed(
                entity.Model,
                x => Renamed(x, old, module.Name, entity.Module.Name)
            );

            entity.Model = model with
            {
                Properties = new EquatableArray<PropertyModel>([
                    .. model.Properties.Select(x =>
                        Calls(x.Default, old)
                            ? x with
                            {
                                Default = x.Default!.Naming(module.Name)
                                    .SeenFrom(entity.Module.Name),
                            }
                        : x.Kept is { } kept
                            ? x with
                            {
                                Kept = SchemaCallModules.Following(
                                    kept,
                                    old,
                                    module.Name,
                                    entity.Module.Name
                                ),
                            }
                        : x
                    ),
                ]),
                Indexes = SchemaCallModules.Following(
                    entity.Model.Indexes,
                    old,
                    module.Name,
                    entity.Module.Name
                ),
            };

            Place(entity);
            MarkChanged(entity);
        }

        _kept.ChangeColumns(x =>
            Calls(x.Default, old)
                ? x with
                {
                    Default = x.Default!.Naming(module.Name).SeenFrom(x.Module),
                }
                : null
        );
    }

    // References may write the name of the module, which is now another.
    private void WriteAnew(ReplayedModule module)
    {
        var referred = module
            .Entities.Values.SelectMany(x =>
                _references.Of(x).Select(r => (r.Owner, r.Member, Target: x))
            )
            .ToList();

        foreach (var (owner, member, target) in referred)
        {
            var written = WrittenIn(owner, target);

            // Most are of the module itself and name none; their tables have moved with it already.
            if (
                owner.Module == module
                && owner.Model.References.All(x => x.Name != member || x.TargetEntity == written)
            )
            {
                continue;
            }

            owner.Model = Retargeted(owner.Model, [member], written);
            Place(owner);
            MarkChanged(owner);
        }
    }

    public ReplayedEntity Add(ReplayedModule module, EntityModel model, Touch touch)
    {
        model = Numbered(model);
        var entity = new ReplayedEntity(++_order, module, model) { Touched = touch };
        module.Entities.Add(model.Name, entity);
        Place(entity);
        _references.Follow(entity);
        _references.Arrived(entity);
        MarkChanged(entity);

        return entity;
    }

    public void Replace(ReplayedEntity entity, EntityModel model, Touch touch)
    {
        entity.Model = Numbered(model);
        entity.Touched = touch;
        _references.Follow(entity);
        Place(entity);
        MarkChanged(entity);
    }

    /// <summary>After each change: the indexes hold the columns of the parts that they name (096).</summary>
    public void HoldPartColumns()
    {
        foreach (var (entity, indexes) in _partColumns.TakeHeld())
        {
            entity.Model = entity.Model with { Indexes = indexes };
            entity.Module.Put(entity.Id, entity.Model);
        }
    }

    /// <summary>Gives an entity another name, another module or both, and follows it wherever it is named.</summary>
    public void Move(ReplayedEntity entity, ReplayedModule module, string name, Touch touch)
    {
        var old = entity.QualifiedName;
        var oldModule = entity.Module;
        var referrers = _references.Of(entity);

        oldModule.Entities.Remove(entity.Name);

        if (oldModule != module)
        {
            oldModule.Take(entity.Id);
        }

        entity.Module = module;
        entity.Model = SessionsInModule.Of(
            entity.Model with
            {
                Name = name,
            },
            oldModule.Name,
            module.Name,
            SessionsSeenBy(module)
        );

        // Its own references are written for the module that it is in now.
        foreach (var reference in entity.Model.References.Select(x => x.Name).ToList())
        {
            if (_references.TargetOf(entity, reference) is { } target)
            {
                entity.Model = Retargeted(entity.Model, [reference], WrittenIn(entity, target));
            }
        }

        entity.Touched = touch;
        module.Entities.Add(name, entity);

        // Those that mean it are written with its new name, before anything reads them by it.
        foreach (var referrer in referrers.GroupBy(x => x.Owner))
        {
            var owner = referrer.Key;
            var members = new HashSet<string>(referrer.Select(x => x.Member));
            owner.Model = Retargeted(owner.Model, members, WrittenIn(owner, entity));
            Place(owner);
            MarkChanged(owner);
        }

        Place(entity);
        _references.Follow(entity);
        _references.Arrived(entity);
        MarkChanged(entity);
        _kept.Relocate(entity);
        Retarget(old, new KeptTarget(entity.QualifiedName, name));
    }

    /// <summary>Makes a reference mean that entity, whatever it is written with.</summary>
    public void BindReference(ReplayedEntity owner, string member, ReplayedEntity target) =>
        _references.Bind(owner, member, target);

    /// <summary>Lets a reference go of what it means.</summary>
    public void ReleaseReference(ReplayedEntity owner, string member) =>
        _references.Release(owner, member);

    /// <summary>Before a member takes another name: what it means goes with it.</summary>
    public void RenameReference(ReplayedEntity owner, string from, string to) =>
        _references.Rename(owner, from, to);

    /// <summary>After a member took another name, what is kept of the keys that are read through it follows it.</summary>
    public void RenameKeyMember(ReplayedEntity entity, string from, string to) =>
        _kept.RenameMember(new KeyMember(entity.Id, from), to);

    /// <summary>After a member of the target of a reference took another name, a kept owner knows the part by it.</summary>
    public void RenameKeptPart(ReplayedEntity owner, string reference, string from, string to) =>
        _kept.RenamePart(owner, reference, from, to);

    /// <summary>After a member was dropped, no other one is what is kept of the keys that were read through it.</summary>
    public void DropKeyMember(ReplayedEntity entity, string member) =>
        _kept.RenameMember(new KeyMember(entity.Id, member), string.Empty);

    /// <summary>
    /// Before it is read which parts of a key the kept references hold, each part takes the name that it has now. While
    /// an entity has no key, as between two statements of a 'declare', they are what they were.
    /// </summary>
    public void NameKeyParts()
    {
        var names = _kept
            .CompositeTargets()
            .ToDictionary(x => x, x => KeyParts.NamesOf(Find(x)!, _references, Convention))
            .Where(x => x.Value.Count > 0)
            .ToDictionary(x => x.Key, x => x.Value);

        if (names.Count > 0)
        {
            _kept.NameKeyParts(names);
        }
    }

    /// <summary>The entities that have a reference that means that one.</summary>
    public IEnumerable<ReplayedEntity> Referrers(ReplayedEntity target) =>
        _references.Of(target).Select(x => x.Owner).Distinct();

    public void Keep(
        ReplayedEntity entity,
        List<KeptColumn> references,
        Dictionary<string, SharedReferenceKept> shared,
        string since,
        Touch touch
    )
    {
        entity.Module.Take(entity.Id);
        entity.Kept = new KeptState(++_order, since, references) { Shared = shared };
        entity.Touched = touch;
        Place(entity);
        MarkChanged(entity);

        foreach (var referrer in Referrers(entity).ToList())
        {
            MarkChanged(referrer);
        }
    }

    public void Restore(ReplayedEntity entity, Touch touch)
    {
        _kept.Withdraw(entity);
        entity.Kept = null;
        entity.Touched = touch;
        Place(entity);
        MarkChanged(entity);
    }

    public void Drop(ReplayedEntity entity)
    {
        var referrers = Referrers(entity).ToList();

        _references.ReleaseAll(entity);
        _unindexed.Remove(entity);
        _tables.Remove(entity);
        _kept.Drop(entity);
        entity.Module.Entities.Remove(entity.Name);
        entity.Module.Take(entity.Id);
        entity.IsDropped = true;
        MarkChanged(entity);

        foreach (var referrer in referrers.Where(x => x != entity))
        {
            MarkChanged(referrer);
        }

        Retarget(entity.QualifiedName, new KeptTarget(null, entity.Name));
    }

    /// <summary>The entities that changed and that the rules have not seen since, which they see now.</summary>
    public IReadOnlyList<ReplayedEntity> TakeChanged()
    {
        var changed = _changed.ToList();
        _changed.Clear();

        return changed;
    }

    /// <summary>The modules and entities that were put somewhere since this was last asked.</summary>
    public (IReadOnlyList<ReplayedModule>, IReadOnlyList<ReplayedEntity>) TakePlaced()
    {
        var placed = (_placedModules.ToList(), _placedEntities.ToList());
        _placedModules.Clear();
        _placedEntities.Clear();

        return placed;
    }

    public KeptColumn? Column(ReplayedEntity entity, string member) => _kept.Column(entity, member);

    /// <summary>Every kept column of the table of the entity, those of its references included when it is kept.</summary>
    public IEnumerable<KeptColumn> ColumnsOf(ReplayedEntity entity) => _kept.ColumnsOf(entity);

    /// <summary>What has a default in the table of the entity: its members, and those that left and kept their column.</summary>
    public IEnumerable<PropertyModel> FilledMembersOf(ReplayedEntity entity) =>
        entity.Model.Properties.Concat(ColumnsOf(entity).Select(x => x.AsMember()));

    public void AddColumn(ReplayedEntity entity, KeptColumn column, Touch touch)
    {
        _kept.Add(entity, ++_order, column);
        entity.Touched = touch;
        MarkChanged(entity);
    }

    /// <summary>Records a kept column that changed, of a member or of a reference of a kept entity.</summary>
    public void ChangeColumn(ReplayedEntity entity, KeptColumn column, Touch touch)
    {
        _kept.Change(entity, column);
        entity.Touched = touch;
        MarkChanged(entity);
    }

    public void RemoveColumn(ReplayedEntity entity, string member, Touch touch)
    {
        _kept.Remove(entity, member);
        entity.Touched = touch;
        MarkChanged(entity);
    }

    /// <summary>Takes the column of a reference that a kept entity drops.</summary>
    public void DropKeptReference(ReplayedEntity entity, string member) =>
        _kept.RemoveReference(entity, member);

    /// <summary>A kept entity whose table is <paramref name="table"/> on either database.</summary>
    public ReplayedEntity? KeptHolding(TableRef table) =>
        IndexedTables()?.Holding(table).FirstOrDefault(x => x.IsKept);

    /// <summary>
    /// Another entity in the table of that one, where one of the two is kept. Two live ones may share a table between
    /// two statements, as they exchange theirs; a kept table is one that nothing else is in at any point.
    /// </summary>
    public ReplayedEntity? SharingAKeptTable(ReplayedEntity entity) =>
        IndexedTables()
            ?.Sharing(entity)
            .Where(x => entity.IsKept || x.IsKept)
            .OrderBy(x => x.Id)
            .FirstOrDefault();

    // None while no entity is kept, and then no table is a kept one.
    private TableIndex? IndexedTables()
    {
        if (_kept.Entities.Count == 0)
        {
            return null;
        }

        foreach (var entity in _unindexed)
        {
            _tables.Set(entity, TableOf(entity));
        }

        _unindexed.Clear();

        return _tables;
    }

    public TableRef TableOf(ReplayedEntity entity) => TableOf(entity.Module, entity.Model);

    public TableRef TableOf(ReplayedModule module, EntityModel model) =>
        EntityTables.Of(model, SchemaOf(module), Convention);

    public string SchemaOf(ReplayedModule module) =>
        EntityTables.SchemaOf(module.Name, module.Schema, Convention);

    public Touch Touch(LocationInfo location) => new(location, ++_sequence);

    /// <summary>
    /// The state at this point. The parts of keys that are kept take the names that they have here, see
    /// <see cref="NameKeyParts"/>.
    /// </summary>
    public SchemaState Snapshot()
    {
        NameKeyParts();

        var modules = _modules
            .Where(x => x.KeptSince is null)
            .Select(x => x.Version(SessionsSeenBy))
            .ToArray();

        var columns = _kept.Columns;
        var entities = _kept.Entities;
        var keptModules = _kept.Modules;
        var bindings = _references.ById;

        var extensions = _extensions;

        return new SchemaState(
            new OnDemandList<SchemaModel>(() => modules.Select(x => x.Model)),
            new OnDemandList<KeptColumn>(() => columns.Values),
            new OnDemandList<KeptEntity>(() => entities.Values),
            new OnDemandList<KeptModule>(() => keptModules.Values),
            new OnDemandList<EntityIdentity>(() => modules.SelectMany(x => x.Identities))
        )
        {
            Targets = new OnDemandList<ReferenceTarget>(() =>
                TargetsOf(modules.SelectMany(x => x.Identities), entities.Values, bindings)
            ),
            Extensions = new OnDemandList<ReplayedExtension>(() => extensions.Values),
            Database = Target,
        };
    }

    // In the order of the owners and then of their members, whatever the order of the dictionary.
    private static IEnumerable<ReferenceTarget> TargetsOf(
        IEnumerable<EntityIdentity> live,
        IEnumerable<KeptEntity> kept,
        ImmutableDictionary<(int Owner, string Member), int> bindings
    )
    {
        var owners = live.ToDictionary(
            x => x.Id,
            x => QualifiedEntityName.From(x.Module, x.Entity)
        );

        var keptNames = kept.ToDictionary(
            x => x.Id,
            x => QualifiedEntityName.From(x.Module, x.Entity.Name)
        );

        foreach (
            var binding in bindings
                .OrderBy(x => x.Key.Owner)
                .ThenBy(x => x.Key.Member, StringComparer.Ordinal)
        )
        {
            if (
                owners.TryGetValue(binding.Key.Owner, out var owner)
                && (
                    owners.TryGetValue(binding.Value, out var target)
                    || keptNames.TryGetValue(binding.Value, out target)
                )
            )
            {
                yield return new ReferenceTarget(owner, binding.Key.Member, target);
            }
        }
    }

    private void MarkChanged(ReplayedEntity entity)
    {
        _changed.Add(entity);
        _partColumns.Changed(entity);
    }

    // Puts the entity where its state says: in its table, and among the live ones of its module or among the kept.
    private void Place(ReplayedEntity entity)
    {
        _unindexed.Add(entity);
        _placedEntities.Add(entity);
        _hasCallsAcross |=
            entity.Model.Properties.Any(x =>
                x.Default?.Call?.Library is not null
                || x.Kept?.Calls.Any(y => y.Library is not null) == true
            )
            || SessionReads.Of(entity.Model).Any(x => x.Module is not null)
            || entity
                .Model.Indexes.SelectMany(x => x.Members)
                .SelectMany(x => x.Calls)
                .Any(x => x.Library is not null);

        if (entity.IsKept)
        {
            _kept.Place(entity);
        }
        else
        {
            entity.Module.Put(entity.Id, entity.Model);
        }
    }

    private void MovingTables(ReplayedModule module, Touch touch, Action change)
    {
        change();
        _placedModules.Add(module);

        foreach (var entity in module.Entities.Values.OrderBy(x => x.Id))
        {
            Place(entity);
            entity.Touched = touch;
            MarkChanged(entity);
        }
    }

    // Each collection with a table takes a number of its own the first time, which its table keeps (048).
    private EntityModel Numbered(EntityModel model) =>
        model.Collections.All(x => x.Serial != 0)
            ? model
            : model with
            {
                Collections = new EquatableArray<TableCollectionModel>([
                    .. model.Collections.Select(x =>
                        x.Serial == 0 ? x with { Serial = ++_order } : x
                    ),
                ]),
            };

    private void Retarget(QualifiedEntityName from, KeptTarget to) =>
        _kept.Retarget(new Dictionary<QualifiedEntityName, KeptTarget> { [from] = to });

    // The name of the target as a reference of the owner writes it.
    private static string WrittenIn(ReplayedEntity owner, ReplayedEntity target) =>
        owner.Module == target.Module ? target.Name : $"{target.Module.Name}.{target.Name}";

    private static EntityModel Retargeted(EntityModel model, HashSet<string> members, string to) =>
        model with
        {
            References = new EquatableArray<ReferenceModel>([
                .. model.References.Select(x =>
                    members.Contains(x.Name) ? x with { TargetEntity = to } : x
                ),
            ]),
        };

    private static bool Calls(MemberDefault? value, string module) =>
        value?.Call?.Library == module;

    // Each with its module. A column that stays of a member that left has no default of the session.
    private static IEnumerable<SessionName> SessionsReadBy(ReplayedEntity entity) =>
        SessionReads.Of(entity.Model).Select(x => x.Of(entity.Module.Name));

    private static SessionName Renamed(SessionName value, string from, string to, string reader) =>
        value.Module == from ? SessionName.InModule(to, value.Name).SeenFrom(reader) : value;
}
