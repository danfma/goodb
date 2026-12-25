using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>An entity as a unit sees it.</summary>
/// <param name="Model">The declaration.</param>
/// <param name="Module">The module that declares it.</param>
/// <param name="DefaultSchema">
/// The database schema of the module, which the <c>@table</c> of the entity may replace: <see cref="EntityTables"/> says
/// where the table is.
/// </param>
/// <param name="ClrName">
/// How the generated units name its type: in full when it is in another namespace than theirs, or when another module
/// uses the same name.
/// </param>
internal sealed record CatalogEntity(
    EntityModel Model,
    string Module,
    string DefaultSchema,
    string ClrName
)
{
    /// <summary>What a column that refers to an entity without a single key, or to none, is declared as.</summary>
    public const string KeyTypeWithoutKey = "Uuid";

    /// <summary>
    /// The member that is the key, or the first of the members that are; <see langword="null"/> without one.
    /// </summary>
    public PropertyModel? Key =>
        EntityColumns.SingleKey(Model) ?? Model.Properties.FirstOrDefault(x => x.IsPrimary);

    /// <summary>
    /// The type of the column that refers to this entity: the key's, or <c>Uuid</c> when no single member is the
    /// key, as the DDL declares it.
    /// </summary>
    public string KeyType => Key?.DslType ?? KeyTypeWithoutKey;
}

/// <summary>
/// The entities of every module. A name means the entity of the module that uses it; only when that module has
/// none does it mean the one other entity of that name. An abstract entity has no table, so no unit means it by a
/// name. A reference to one is refused (ORM096); it is still resolved here, so that the units of that file are read
/// as written instead of as referring to a namesake.
/// </summary>
internal sealed class EntityCatalog
{
    private readonly Dictionary<string, SortedDictionary<string, CatalogEntity>> _entities = new(
        System.StringComparer.Ordinal
    );

    private readonly Dictionary<(string Module, string Name), CatalogEntity> _templates = new();

    private readonly Dictionary<
        (string Module, string Name),
        IReadOnlyList<ListPosition>
    > _positions = new();

    /// <summary>The catalog as the units of <paramref name="unitNamespace"/> see it.</summary>
    public EntityCatalog(
        IEnumerable<SchemaModel> schemas,
        GeneratorConfig config,
        string unitNamespace
    )
    {
        var files = schemas.ToList();

        var homonyms = new HashSet<string>(
            files
                .SelectMany(
                    x => x.Entities,
                    (schema, entity) => (schema.ModuleName, Entity: entity)
                )
                .Where(x => !x.Entity.IsTemplate)
                .GroupBy(x => x.Entity.Name, System.StringComparer.Ordinal)
                .Where(x => x.Select(d => d.ModuleName).Distinct().Count() > 1)
                .Select(x => x.Key),
            System.StringComparer.Ordinal
        );

        // File by file, so that nothing is looked up by a schema, whose hash is that of all it declares.
        foreach (var schema in files)
        {
            var @namespace = config.NamespaceOf(schema.FilePath, schema.ModuleName);

            // A list reaches the entities of its own file alone.
            var positions = ListPosition.ByElement(schema.Entities);

            foreach (var entity in schema.Entities)
            {
                var isInScope = @namespace == unitNamespace && !homonyms.Contains(entity.Name);

                Add(
                    schema,
                    entity,
                    isInScope ? entity.Name : $"global::{@namespace}.{entity.Name}",
                    config.Naming
                );

                if (!entity.IsTemplate && positions.TryGetValue(entity.Name, out var kept))
                {
                    _positions[(schema.ModuleName, entity.Name)] = kept;
                }
            }
        }
    }

    /// <summary>
    /// How many times what was asked for was an entity that lacks members for a broken alias or a refused trait: what
    /// would be found wrong with a unit that reaches one follows from that (035).
    /// </summary>
    public int LackingEntitiesReached { get; private set; }

    /// <summary>The entity <paramref name="name"/> means in <paramref name="module"/>, if it means exactly one.</summary>
    public CatalogEntity? Find(string name, string module)
    {
        if (!_entities.TryGetValue(name, out var byModule))
        {
            return null;
        }

        var found =
            byModule.TryGetValue(module, out var own) ? own
            : byModule.Count == 1 ? byModule.Values.First()
            : null;

        if (found is { Model.LacksMembers: true })
        {
            LackingEntitiesReached++;
        }

        return found;
    }

    /// <summary>The members of <paramref name="entity"/> that a list keeps the position of its elements in.</summary>
    public IReadOnlyList<ListPosition> PositionsOf(CatalogEntity entity) =>
        _positions.TryGetValue((entity.Module, entity.Model.Name), out var positions)
            ? positions
            : [];

    /// <summary>The entity a reference of <paramref name="owner"/> points to.</summary>
    public CatalogEntity? Target(CatalogEntity owner, ReferenceModel reference) =>
        _templates.TryGetValue((owner.Module, reference.TargetEntity), out var template)
            ? template
            : Find(reference.TargetEntity, owner.Module);

    /// <summary>
    /// The type of the column of a reference. A reference to an entity that is not there has one too: the schema says what is
    /// wrong with it, and a unit that only reads the column has nothing to add.
    /// </summary>
    public string KeyTypeOf(CatalogEntity owner, ReferenceModel reference) =>
        Target(owner, reference)?.KeyType ?? CatalogEntity.KeyTypeWithoutKey;

    /// <summary>Reports why <see cref="Find"/> found nothing for a unit (ORM010 or ORM043).</summary>
    public DiagnosticInfo Unresolved(string unitName, string name, LocationInfo location)
    {
        if (!_entities.ContainsKey(name) && IsTrait(name))
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.TraitAsType,
                location,
                new EquatableArray<string>([$"Unit '{unitName}' cannot use", name])
            );
        }

        return _entities.TryGetValue(name, out var byModule)
            ? new DiagnosticInfo(
                DiagnosticDescriptors.AmbiguousEntity,
                location,
                new EquatableArray<string>([unitName, name, string.Join(", ", byModule.Keys)])
            )
            : new DiagnosticInfo(
                DiagnosticDescriptors.UnknownQueryEntity,
                location,
                new EquatableArray<string>([unitName, name])
            );
    }

    private bool IsTrait(string name) =>
        _templates.Values.Any(x => x.Model.Kind == EntityKind.Trait && x.Model.Name == name);

    private void Add(
        SchemaModel schema,
        EntityModel entity,
        string clrName,
        NamingConvention convention
    )
    {
        var catalogued = new CatalogEntity(
            entity,
            schema.ModuleName,
            EntityTables.SchemaOf(schema, convention),
            clrName
        );

        if (entity.IsTemplate)
        {
            _templates[(schema.ModuleName, entity.Name)] = catalogued;

            return;
        }

        if (!_entities.TryGetValue(entity.Name, out var byModule))
        {
            byModule = new SortedDictionary<string, CatalogEntity>(System.StringComparer.Ordinal);
            _entities[entity.Name] = byModule;
        }

        byModule[schema.ModuleName] = catalogued;
    }
}
