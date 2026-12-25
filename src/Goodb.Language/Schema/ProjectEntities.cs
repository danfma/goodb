using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>An entity of a project, with what does not depend on who asks for it.</summary>
/// <param name="model">The declaration.</param>
/// <param name="module">The module that declares it.</param>
/// <param name="defaultSchema">The database schema of the module.</param>
/// <param name="namespace">The namespace of its type.</param>
/// <param name="hasHomonym">Whether another module declares an entity of the same name.</param>
internal sealed class DeclaredEntity(
    EntityModel model,
    string module,
    string defaultSchema,
    string @namespace,
    bool hasHomonym
)
{
    public EntityModel Model => model;

    public string Module => module;

    /// <summary>The entity as the units of <paramref name="unitNamespace"/> name it.</summary>
    public CatalogEntity SeenFrom(string unitNamespace) =>
        new(
            model,
            module,
            defaultSchema,
            @namespace == unitNamespace && !hasHomonym
                ? model.Name
                : $"global::{@namespace}.{model.Name}"
        );
}

/// <summary>
/// The entities of every module of a project, gathered once: what the units of each namespace look up through an
/// <see cref="EntityCatalog"/>.
/// </summary>
internal sealed class ProjectEntities
{
    private readonly Dictionary<string, SortedDictionary<string, DeclaredEntity>> _tables = new(
        System.StringComparer.Ordinal
    );

    private readonly Dictionary<(string Module, string Name), DeclaredEntity> _templates = new();

    private readonly Dictionary<
        (string Module, string Name),
        IReadOnlyList<ListPosition>
    > _positions = new();

    /// <param name="schemas">The schemas of every file, each entity declared once.</param>
    /// <param name="settings">The settings of the project.</param>
    public ProjectEntities(IEnumerable<SchemaModel> schemas, ProjectSettings settings)
    {
        Settings = settings;
        var files = schemas.ToList();
        var homonyms = HomonymsOf(files);

        // File by file, so that nothing is looked up by a schema, whose hash is that of all it declares.
        foreach (var schema in files)
        {
            var @namespace = settings.NamespaceOf(schema.FilePath, schema.ModuleName);
            var defaultSchema = EntityTables.SchemaOf(schema, settings.Naming);

            // A list reaches the entities of its own file alone.
            var positions = ListPosition.ByElement(schema.Entities);

            foreach (var entity in schema.Entities)
            {
                Add(
                    new DeclaredEntity(
                        entity,
                        schema.ModuleName,
                        defaultSchema,
                        @namespace,
                        homonyms.Contains(entity.Name)
                    )
                );

                if (!entity.IsTemplate && positions.TryGetValue(entity.Name, out var kept))
                {
                    _positions[(schema.ModuleName, entity.Name)] = kept;
                }
            }
        }
    }

    public ProjectSettings Settings { get; }

    /// <summary>The entities with a table that have the name, by their module; null when there is none.</summary>
    public IReadOnlyDictionary<string, DeclaredEntity>? Named(string name) =>
        _tables.TryGetValue(name, out var byModule) ? byModule : null;

    /// <summary>The abstract entity or trait that the module declares by the name, if any.</summary>
    public DeclaredEntity? Template(string module, string name) =>
        _templates.TryGetValue((module, name), out var template) ? template : null;

    public bool IsTrait(string name) =>
        _templates.Values.Any(x => x.Model.Kind == EntityKind.Trait && x.Model.Name == name);

    /// <summary>The members of an entity that a list keeps the position of its elements in.</summary>
    public IReadOnlyList<ListPosition> PositionsOf(string module, string name) =>
        _positions.TryGetValue((module, name), out var positions) ? positions : [];

    private void Add(DeclaredEntity declared)
    {
        if (declared.Model.IsTemplate)
        {
            _templates[(declared.Module, declared.Model.Name)] = declared;

            return;
        }

        if (!_tables.TryGetValue(declared.Model.Name, out var byModule))
        {
            byModule = new SortedDictionary<string, DeclaredEntity>(System.StringComparer.Ordinal);
            _tables[declared.Model.Name] = byModule;
        }

        byModule[declared.Module] = declared;
    }

    private static HashSet<string> HomonymsOf(IEnumerable<SchemaModel> files) =>
        new(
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
}
