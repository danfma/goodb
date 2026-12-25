using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Replay;

/// <summary>A module of a <see cref="ReplayedDatabase"/>, which alone changes it.</summary>
internal sealed class ReplayedModule
{
    private ModuleVersion? _version;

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

    /// <summary>The module as it is now, which later changes leave as it is.</summary>
    public ModuleVersion Version() => _version ??= new ModuleVersion(Name, Path, Schema, Live);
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
        ImmutableSortedDictionary<int, EntityModel> entities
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
