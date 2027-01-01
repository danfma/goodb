using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// A module of a <see cref="ReplayedDatabase"/>, which alone changes its entities and its name; its session values are
/// put by the statements about them.
/// </summary>
internal sealed class ReplayedModule
{
    private ModuleVersion? _version;

    private ImmutableSortedDictionary<string, ReplayedSession> _sessions =
        ImmutableSortedDictionary.Create<string, ReplayedSession>(StringComparer.Ordinal);

    private ImmutableSortedDictionary<string, DatabaseFunction> _functions =
        ImmutableSortedDictionary.Create<string, DatabaseFunction>(StringComparer.Ordinal);

    private ImmutableSortedDictionary<string, EntityModel> _views =
        ImmutableSortedDictionary.Create<string, EntityModel>(StringComparer.Ordinal);

    public ReplayedModule(int order, string name, string? schema, string path)
    {
        Order = order;
        Name = name;
        Schema = schema;
        Path = path;
    }

    public int Order { get; }

    public string Name { get; private set; }

    /// <summary>The database schema that <c>@schema</c> gives it, or none.</summary>
    public string? Schema { get; private set; }

    /// <summary>The migration that created it.</summary>
    public string Path { get; }

    /// <summary>The migration that kept it, or none while it is live.</summary>
    public string? KeptSince { get; private set; }

    /// <summary>Its entities by name, the kept ones included.</summary>
    public Dictionary<string, ReplayedEntity> Entities { get; } = new(StringComparer.Ordinal);

    // The live entities in their order. It is persistent, so that each state holds its own at the cost of what changed.
    public ImmutableSortedDictionary<int, EntityModel> Live { get; private set; } =
        ImmutableSortedDictionary<int, EntityModel>.Empty;

    /// <summary>Its session values (041), by name.</summary>
    public IEnumerable<ReplayedSession> Sessions => _sessions.Values;

    /// <summary>Its session values as they are under the name it has now.</summary>
    public IReadOnlyList<SessionValueModel> SessionValues =>
        [.. _sessions.Values.Select(x => x.In(Name, Path))];

    /// <summary>Its views (099), by name.</summary>
    public IReadOnlyList<EntityModel> Views =>
        [.. _views.Values.Select(x => x with { Module = Name })];

    public ReplayedSession? Session(string name) =>
        _sessions.TryGetValue(name, out var session) ? session : null;

    public void Put(ReplayedSession session)
    {
        _sessions = _sessions.SetItem(session.Name, session);
        _version = null;
    }

    public void Forget(string session)
    {
        _sessions = _sessions.Remove(session);
        _version = null;
    }

    /// <summary>Its functions of the database (066), by name.</summary>
    public IReadOnlyList<DatabaseFunction> Functions => [.. _functions.Values];

    public DatabaseFunction? Function(string name) =>
        _functions.TryGetValue(name, out var function) ? function : null;

    public void Put(DatabaseFunction function)
    {
        _functions = _functions.SetItem(function.Name, function);
        _version = null;
    }

    public void ForgetFunction(string function)
    {
        _functions = _functions.Remove(function);
        _version = null;
    }

    public bool HasView(string name) => _views.ContainsKey(name);

    public void PutView(EntityModel view)
    {
        _views = _views.SetItem(view.Name, view);
        _version = null;
    }

    public void ForgetView(string view)
    {
        _views = _views.Remove(view);
        _version = null;
    }

    public void Put(int order, EntityModel entity)
    {
        Live = Live.SetItem(order, entity);
        _version = null;
    }

    public void Take(int order)
    {
        Live = Live.Remove(order);
        _version = null;
    }

    public void Become(string name, string? schema, string? keptSince)
    {
        Name = name;
        Schema = schema;
        KeptSince = keptSince;
        _version = null;
    }

    /// <summary>A value of the session of another module changed, which this one may read (123).</summary>
    public void SeeOtherSessions() => _version = null;

    /// <summary>The module as it is now, which later changes leave as it is.</summary>
    /// <param name="seenBy">The session values of the database as a module reads them (123).</param>
    public ModuleVersion Version(Func<ReplayedModule, IReadOnlyList<SessionValueModel>> seenBy) =>
        _version ??= new ModuleVersion(
            Name,
            Path,
            Schema,
            Live,
            Views,
            SessionValues,
            seenBy(this),
            Functions
        );
}

/// <summary>A module at one point, whose <see cref="SchemaModel"/> is built once it is asked for.</summary>
internal sealed class ModuleVersion
{
    private readonly Lazy<SchemaModel> _model;
    private readonly string _name;
    private readonly ImmutableSortedDictionary<int, EntityModel> _entities;

    public ModuleVersion(
        string name,
        string path,
        string? schema,
        ImmutableSortedDictionary<int, EntityModel> entities,
        IReadOnlyList<EntityModel> views,
        IReadOnlyList<SessionValueModel> sessions,
        IReadOnlyList<SessionValueModel> seenSessions,
        IReadOnlyList<DatabaseFunction> functions
    )
    {
        _name = name;
        _entities = entities;
        _model = new Lazy<SchemaModel>(() =>
            new SchemaModel(
                name,
                path,
                new EquatableArray<EntityModel>([.. entities.Values]),
                new EquatableArray<DiagnosticInfo>([]),
                schema
            )
            {
                Views = new EquatableArray<EntityModel>([.. views]),
                Sessions = new EquatableArray<SessionValueModel>([.. sessions]),
                SeenSessions = new EquatableArray<SessionValueModel>([.. seenSessions]),
                ModuleFunctions = new EquatableArray<DatabaseFunction>([.. functions]),
            }
        );
    }

    public SchemaModel Model => _model.Value;

    public IEnumerable<EntityIdentity> Identities =>
        _entities.Select(x => new EntityIdentity(_name, x.Value.Name, x.Key));
}

/// <summary>A list of a state, made once somebody reads it.</summary>
internal sealed class OnDemandList<T>(Func<IEnumerable<T>> items) : IReadOnlyList<T>
{
    private readonly Lazy<T[]> _items = new(() => [.. items()]);

    public int Count => _items.Value.Length;

    public T this[int index] => _items.Value[index];

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items.Value).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
        GetEnumerator();
}
