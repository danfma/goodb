using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;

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

    // Those declared before (ORM013, ORM131), which only a reference of their own module may still reach.
    private readonly Dictionary<(string Module, string Name), DeclaredEntity> _repeated = new();

    private readonly Dictionary<(string Module, string Name), List<ListPosition>> _positions =
        new();

    private readonly Dictionary<(string Module, string Name), SessionValueAccess> _sessions = new();

    private readonly List<PolicedEntity> _policed = [];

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

            DeclaredEntity Declared(EntityModel entity) =>
                new(
                    entity,
                    schema.ModuleName,
                    defaultSchema,
                    @namespace,
                    homonyms.Contains(entity.Name)
                );

            foreach (var value in schema.Sessions)
            {
                _sessions[(schema.ModuleName, value.Name)] = SessionValueAccess.Of(
                    settings,
                    schema.ModuleName,
                    value
                );
            }

            foreach (var entity in schema.Entities)
            {
                Add(Declared(entity));

                if (entity.Policies.Count > 0 && !entity.IsTemplate)
                {
                    var table = EntityTables.Of(entity, defaultSchema, settings.Naming);

                    _policed.Add(
                        new PolicedEntity(
                            PostgreSqlRenderer.Instance.QualifyTable(table),
                            $"global::{@namespace}.{entity.Name}Binding"
                        )
                    );
                }
            }

            foreach (var entity in schema.Repeated)
            {
                _repeated[(schema.ModuleName, entity.Name)] = Declared(entity);
            }

            // A list reaches the entities of its own file alone, those declared before among them.
            foreach (var kept in ListPosition.ByElement(schema.Reachable))
            {
                Keep(schema.ModuleName, kept.Key, kept.Value);
            }
        }
    }

    public ProjectSettings Settings { get; }

    /// <summary>The entities of every module whose tables have a policy.</summary>
    public IReadOnlyList<PolicedEntity> Policed => _policed;

    public SessionValueAccess? SessionValue(string module, string name) =>
        _sessions.TryGetValue((module, name), out var value) ? value : null;

    /// <summary>The entities with a table that have the name, by their module; null when there is none.</summary>
    public IReadOnlyDictionary<string, DeclaredEntity>? Named(string name) =>
        _tables.TryGetValue(name, out var byModule) ? byModule : null;

    /// <summary>The abstract entity or trait that the module declares by the name, if any.</summary>
    public DeclaredEntity? Template(string module, string name) =>
        _templates.TryGetValue((module, name), out var template) ? template : null;

    public bool IsTrait(string name) =>
        _templates.Values.Any(x => x.Model.Kind == EntityKind.Trait && x.Model.Name == name);

    /// <summary>The entity that a reference of the module reaches without its being the one of its name.</summary>
    public DeclaredEntity? Repeated(string module, string name) =>
        Named(name)?.ContainsKey(module) != true && _repeated.TryGetValue((module, name), out var x)
            ? x
            : null;

    /// <summary>
    /// The members of an entity that a list keeps the position of its elements in: those that the declaration which
    /// counts has.
    /// </summary>
    public IReadOnlyList<ListPosition> PositionsOf(string module, string name)
    {
        if (
            !_positions.TryGetValue((module, name), out var positions)
            || Named(name) is not { } byModule
            || !byModule.TryGetValue(module, out var counted)
        )
        {
            return [];
        }

        return [.. positions.Where(x => PositionMember.CanKeep(x.Member, counted.Model))];
    }

    // Once per member: two files that declare the element may each keep a list of it.
    private void Keep(string module, string element, IReadOnlyList<ListPosition> positions)
    {
        if (!_positions.TryGetValue((module, element), out var kept))
        {
            kept = [];
            _positions[(module, element)] = kept;
        }

        kept.AddRange(positions.Where(x => kept.All(y => y.Member != x.Member)));
    }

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
