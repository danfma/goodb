using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Schema;

/// <summary>An entity of a project, with what does not depend on who asks for it.</summary>
/// <param name="model">The declaration.</param>
/// <param name="module">The module that declares it.</param>
/// <param name="defaultSchema">The database schema of the module.</param>
/// <param name="namespace">The namespace of its type.</param>
/// <param name="hasHomonym">Whether another module declares an entity of the same name.</param>
/// <param name="recordOf">The C# record of a <c>record</c>, for the items of the collections.</param>
/// <param name="isWithheld">Whether its type is not generated, for an error of its file or for its name.</param>
internal sealed class ProjectEntity(
    EntityModel model,
    string module,
    string defaultSchema,
    string @namespace,
    bool hasHomonym,
    System.Func<RecordModel, string?> recordOf,
    bool isWithheld
)
{
    public EntityModel Model => model;

    public string Module => module;

    /// <summary>Whether its type is not generated, for an error of its file or for its name.</summary>
    public bool IsWithheld => isWithheld;

    /// <summary>The tables of the entity: its own, and those of its collections (048).</summary>
    public IEnumerable<TableRef> TablesUnder(NamingConvention convention) =>
        CollectionTables
            .Of(model)
            .Prepend(model)
            .Select(x => EntityTables.Of(x, defaultSchema, convention));

    /// <summary>
    /// The same entity with the members that were found for it, and withheld where one of them names a withheld type.
    /// </summary>
    public ProjectEntity With(EntityModel found, bool namesWithheldType) =>
        new(
            found,
            module,
            defaultSchema,
            @namespace,
            hasHomonym,
            recordOf,
            isWithheld || namesWithheldType
        );

    /// <summary>The entity as the units of <paramref name="unitNamespace"/> name it.</summary>
    public CatalogEntity SeenFrom(string unitNamespace)
    {
        var needsQualification = @namespace != unitNamespace || hasHomonym;

        return new CatalogEntity(
            CollectionTables.Readable(model, recordOf),
            module,
            defaultSchema,
            needsQualification ? $"global::{@namespace}.{model.Name}" : model.Name
        )
        {
            Namespace = @namespace,
            NeedsQualification = needsQualification,
        };
    }
}

/// <summary>A <c>record</c> of the project (055).</summary>
/// <param name="TypeName">The C# record with its namespace.</param>
/// <param name="Model">What it declares.</param>
internal sealed record ProjectRecord(string TypeName, RecordModel Model)
{
    /// <summary>The C# record, from the global namespace.</summary>
    public string ClrName => $"global::{TypeName}";

    /// <summary>Whether it is not generated, for an error of its file or for its name.</summary>
    public bool IsWithheld { get; init; }
}

/// <summary>
/// The entities of every module of a project, gathered once: what the units of each namespace look up through an
/// <see cref="EntityCatalog"/>.
/// </summary>
internal sealed class ProjectEntities
{
    private readonly Dictionary<string, SortedDictionary<string, ProjectEntity>> _tables = new(
        System.StringComparer.Ordinal
    );

    private readonly Dictionary<(string Module, string Name), ProjectEntity> _templates = new();

    private readonly Dictionary<(string Module, string Name), ProjectRecord> _records;

    // Those declared before (ORM013, ORM131), which only a reference of their own module may still reach.
    private readonly Dictionary<(string Module, string Name), ProjectEntity> _repeated = new();

    private readonly Dictionary<(string Module, string Name), List<ListPosition>> _positions =
        new();

    private readonly Dictionary<(string Module, string Name), SessionValueAccess> _sessions = new();

    private List<PolicedEntity> _policed = [];

    private readonly IReadOnlyList<SchemaModel> _files;

    private ProjectEntities(
        IReadOnlyList<SchemaModel> files,
        ProjectSettings settings,
        FunctionLookup? defaultFunctions,
        WithheldDeclarations? withheld
    )
    {
        Settings = settings;
        Withheld = withheld ?? WithheldDeclarations.None;
        Functions = new ProjectFunctions(files, settings.Database, this);
        DefaultFunctions = defaultFunctions ?? Functions.Find;
        Targets = ReferenceTargets.Of([.. files.SelectMany(x => x.Entities)]);
        var homonyms = HomonymsOf(files);

        _records = files
            .SelectMany(x =>
                x.Records.Select(item =>
                    (
                        Key: (x.ModuleName, item.Name),
                        Record: new ProjectRecord(
                            $"{settings.NamespaceOf(x.FilePath, x.ModuleName)}.{item.Name}",
                            item
                        )
                        {
                            IsWithheld =
                                !x.IsValid || Withheld.Holds(DeclaredTypeKind.Record, x, item.Name),
                        }
                    )
                )
            )
            .GroupBy(x => x.Key)
            // Of two of one name (ORM131), the one that is generated.
            .ToDictionary(x => x.Key, x => x.OrderBy(d => d.Record.IsWithheld).First().Record);

        // File by file, so that nothing is looked up by a schema, whose hash is that of all it declares.
        foreach (var schema in files)
        {
            var @namespace = settings.NamespaceOf(schema.FilePath, schema.ModuleName);
            var defaultSchema = EntityTables.SchemaOf(schema, settings.Naming);

            bool IsWithheld(EntityModel entity) =>
                !schema.IsValid || Withheld.Holds(DeclaredTypeKind.Entity, schema, entity.Name);

            ProjectEntity Declared(EntityModel entity) =>
                new(
                    entity,
                    schema.ModuleName,
                    defaultSchema,
                    @namespace,
                    homonyms.Contains(entity.Name),
                    item => Record(item.Module, item.Name)?.TypeName,
                    isWithheld: IsWithheld(entity)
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

                // One that is not generated has no binding to ask, and its error leaves no build to protect.
                if (entity.Policies.Count > 0 && !entity.IsTemplate && !IsWithheld(entity))
                {
                    var table = EntityTables.Of(entity, defaultSchema, settings.Naming);

                    _policed.Add(
                        new PolicedEntity(
                            table,
                            $"global::{@namespace}.{entity.Name}Binding",
                            entity.Policies.Any(x => x.Command is not null)
                        )
                    );

                    // The tables of its collections are held by the policy too (048).
                    _policed.AddRange(
                        CollectionTables
                            .Of(entity)
                            .Select(x => new PolicedEntity(
                                EntityTables.Of(x, defaultSchema, settings.Naming),
                                $"global::{@namespace}.{CollectionTables.BindingOf(x)}",
                                // Its owner has no policy of one command (ORM552).
                                TellsCommands: false
                            ))
                    );
                }
            }

            // Until its query is read, a view has no members, and nothing is said of what reads it.
            foreach (var view in schema.Views)
            {
                Add(Declared(view with { LacksMembers = true }));
            }

            foreach (var entity in schema.Repeated)
            {
                _repeated[(schema.ModuleName, entity.Name)] = Declared(entity);
            }

            // The lists of a file count the elements that they reach, in the file and in those that it refers to.
            foreach (var kept in ListPosition.ByElement(schema.Reachable))
            {
                Keep(kept.Key.Module ?? schema.ModuleName, kept.Key.Name, kept.Value);
            }
        }

        _files = files;
    }

    public ProjectSettings Settings { get; }

    /// <summary>What is told of the names that are resolved, if anything is.</summary>
    public NameIndex? Names { get; private init; }

    /// <summary>What is not generated because its name is taken.</summary>
    public WithheldDeclarations Withheld { get; }

    /// <summary>All declared entities of the project for resolving reference key types (086).</summary>
    public ReferenceTargets Targets { get; }

    /// <summary>The functions of the database that the modules declare (042).</summary>
    public ProjectFunctions Functions { get; private set; }

    /// <summary>
    /// Where the <c>@default</c> of a member left out finds its function: in <see cref="Functions"/>, but for a data statement
    /// of a migration, which writes no call of its own (031).
    /// </summary>
    public FunctionLookup DefaultFunctions { get; }

    /// <summary>
    /// Whether no statement planned over these entities has a session, as those of a migration have none (031).
    /// </summary>
    public bool HasNoSession { get; private set; }

    /// <summary>Every entity, template and view of the project.</summary>
    public IEnumerable<ProjectEntity> Declarations =>
        _templates.Values.Concat(_tables.Values.SelectMany(x => x.Values));

    /// <summary>The entities of every module whose tables have a policy.</summary>
    public IReadOnlyList<PolicedEntity> Policed => _policed;

    /// <summary>The views of every module (099), and what is wrong with those that have no members.</summary>
    public ResolvedViews Views { get; private set; } = ResolvedViews.None;

    /// <summary>
    /// <see cref="Targets"/>, each with the file that declares it, which gives the namespace of its key type to who is in
    /// another one: a view may refer to an entity that its own file does not reach (099).
    /// </summary>
    public ReferenceTargets PlacedTargets() =>
        ReferenceTargets.Of([
            .. _files.SelectMany(
                x => x.Entities,
                (file, entity) => entity with { DeclaredIn = entity.DeclaredIn ?? file.FilePath }
            ),
        ]);

    /// <summary>
    /// The entities that the tables are of, as <c>module.Entity</c> and in order; for a view, those that it reads.
    /// </summary>
    public IReadOnlyList<string> EntitiesOf(IReadOnlyCollection<TableRef> tables) =>
        [
            .. _tables
                .Values.SelectMany(x => x.Values)
                .Where(x => x.TablesUnder(Settings.Naming).Any(tables.Contains))
                .SelectMany(x =>
                    x.Model.View is { } view
                        ? [.. view.Reads]
                        : new[] { QualifiedTypeName.Join(x.Module, x.Model.Name) }
                )
                .Distinct()
                .OrderBy(x => x, System.StringComparer.Ordinal),
        ];

    /// <summary>Those of the tables that the project declares <c>external</c>, in the order of their names.</summary>
    public IReadOnlyList<ExternalRead> ExternalAmong(IReadOnlyCollection<TableRef> tables) =>
        [
            .. _tables
                .Values.SelectMany(x => x.Values)
                .Where(x => x.Model.IsExternal)
                .SelectMany(
                    x => x.TablesUnder(Settings.Naming).Where(tables.Contains),
                    (entity, table) =>
                        new ExternalRead(table, $"external {entity.Model.Noun} {entity.Model.Name}")
                )
                .OrderBy(x => x.Declaration, System.StringComparer.Ordinal),
        ];

    /// <summary>
    /// Whether an entity of the project has its table in the schema of the database, which is then made with the table.
    /// </summary>
    public bool HasTableIn(string schema) =>
        _tables
            .Values.SelectMany(x => x.Values)
            .Where(x => !x.Model.IsExternal && !x.Model.IsView)
            .SelectMany(x => x.TablesUnder(Settings.Naming))
            .Any(x => x.Schema == schema);

    /// <summary>The traits and abstract entities of every module, which <c>extending</c> takes.</summary>
    public IEnumerable<ProjectEntity> Templates => _templates.Values;

    /// <summary>
    /// The <c>record</c> that a module means by the name (048), or null: the module's own, one that is written with
    /// its module, or the only one of the name (049).
    /// </summary>
    public ProjectRecord? Record(string module, string name)
    {
        var written = QualifiedTypeName.Parse(name);

        if (_records.TryGetValue((written.Module ?? module, written.Name), out var record))
        {
            return record;
        }

        if (written.Module is not null)
        {
            return null;
        }

        var others = _records.Where(x => x.Key.Name == written.Name).Take(2).ToList();

        return others.Count == 1 ? others[0].Value : null;
    }

    /// <summary>Whether a C# type is that of a <c>record</c> that is not generated, for an error of its file or for its name.</summary>
    public bool WithholdsRecord(string typeName) =>
        _records.Values.Any(x => x.IsWithheld && x.TypeName == typeName);

    public SessionValueAccess? SessionValue(string module, string name) =>
        _sessions.TryGetValue((module, name), out var value) ? value : null;

    /// <summary>The entities with a table that have the name, by their module; null when there is none.</summary>
    public IReadOnlyDictionary<string, ProjectEntity>? Named(string name) =>
        _tables.TryGetValue(name, out var byModule) ? byModule : null;

    /// <summary>
    /// The entity with a table that the module means by the name: its own, or the only one of the name; null when it
    /// means none, or more than one.
    /// </summary>
    public ProjectEntity? Meant(string name, string module)
    {
        var written = QualifiedTypeName.Parse(name);

        if (Named(written.Name) is not { } byModule)
        {
            return null;
        }

        if (byModule.TryGetValue(written.Module ?? module, out var declared))
        {
            return declared;
        }

        return written.Module is null && byModule.Count == 1 ? byModule.Values.First() : null;
    }

    /// <summary>
    /// Whether an external entity (049) declares the member, itself or through a template that others may extend too.
    /// </summary>
    public bool IsOfAnExternalEntity(PropertyModel member) =>
        _tables
            .Values.SelectMany(x => x.Values)
            .Where(x => x.Model.IsExternal)
            .SelectMany(x => x.Model.Properties)
            .Any(x => x.Name == member.Name && x.NameLocation == member.NameLocation);

    /// <summary>The entities with a table that the module can name: those that each name means to it.</summary>
    public IEnumerable<ProjectEntity> VisibleFrom(string module) =>
        _tables.Keys.Select(x => Meant(x, module)).OfType<ProjectEntity>();

    /// <summary>The abstract entity or trait that the module declares by the name, if any.</summary>
    public ProjectEntity? Template(string module, string name) =>
        _templates.TryGetValue((module, name), out var template) ? template : null;

    /// <summary>
    /// The entity, the template or the view that an extension (106) names: that of its module, or the only one of the name.
    /// Null where there is none, or more than one.
    /// </summary>
    public ProjectEntity? Extended(FunctionInModule member) =>
        Extended(member.Function.Extends!.Name, member.Module);

    /// <summary>The same, of a name that <paramref name="from"/> writes.</summary>
    public ProjectEntity? Extended(string written, string from)
    {
        var (module, name) = QualifiedTypeName.Parse(written);

        if (DeclaredIn(module ?? from, name) is { } declared)
        {
            return declared;
        }

        return module is null && DeclarationsNamed(name) is [var only] ? only : null;
    }

    /// <summary>The entities, the templates and the views of the name, in every module.</summary>
    public IReadOnlyList<ProjectEntity> DeclarationsNamed(string name) =>
        [
            .. _templates
                .Values.Where(x => x.Model.Name == name)
                .Concat(Named(name)?.Values ?? Enumerable.Empty<ProjectEntity>())
                .OrderBy(x => x.Module, System.StringComparer.Ordinal),
        ];

    /// <summary>The declaration of an entity, and those that it extends, itself or through others, each once.</summary>
    public IReadOnlyList<ProjectEntity> OriginsOf(string module, EntityModel entity)
    {
        var found = new List<ProjectEntity>();

        var pending = new Queue<ProjectEntity?>([DeclaredIn(module, entity.Name)]);

        while (pending.Count > 0)
        {
            if (pending.Dequeue() is not { } next || found.Contains(next))
            {
                continue;
            }

            found.Add(next);

            foreach (var extended in next.Model.Extends)
            {
                pending.Enqueue(TemplateMeant(extended, next.Module));
            }
        }

        return found;
    }

    private ProjectEntity? DeclaredIn(string module, string name) =>
        Template(module, name)
        ?? (Named(name) is { } tables && tables.TryGetValue(module, out var table) ? table : null);

    private ProjectEntity? TemplateMeant(string written, string from)
    {
        var (module, name) = QualifiedTypeName.Parse(written);

        return Template(module ?? from, name)
            ?? (
                module is null
                && _templates.Values.Where(x => x.Model.Name == name).Take(2).ToList() is [var only]
                    ? only
                    : null
            );
    }

    public bool IsTrait(string name) =>
        _templates.Values.Any(x => x.Model.Kind == EntityKind.Trait && x.Model.Name == name);

    /// <summary>The entity that a reference of the module reaches without its being the one of its name.</summary>
    public ProjectEntity? Repeated(string module, string name) =>
        Named(name)?.ContainsKey(module) != true && _repeated.TryGetValue((module, name), out var x)
            ? x
            : null;

    /// <summary>
    /// What a member of the module refers to by the name: its template, the entity that only a reference reaches, or the
    /// one that the name means.
    /// </summary>
    public ProjectEntity? Referred(string module, string name) =>
        Template(module, name) ?? Repeated(module, name) ?? Meant(name, module);

    /// <summary>
    /// The members of an entity that a list keeps the position of its elements in: those that the declaration which
    /// counts has, with the reference to the owner of the list. One list for each member.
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

        var targets = ReferenceTargets.Of([
            .. _tables.Values.SelectMany(x => x.Values).Select(x => x.Model),
        ]);

        return
        [
            .. positions
                .Where(x => IsOf(x, counted.Model, targets))
                .GroupBy(x => x.Member, System.StringComparer.Ordinal)
                .Select(x => x.First()),
        ];
    }

    // Apart from the constructor: the query of a view is planned against the entities, which have to be gathered.
    private void ResolveViews(NameIndex? names)
    {
        var found = ViewsOf(names);

        // One whose type is not generated is only read: nothing is written for it.
        Views = found with
        {
            Views = [.. found.Views.Where(x => !_tables[x.Model.Name][x.Module].IsWithheld)],
        };

        // Known only now: a view is read as an entity is, and brings the policies of what it reads (099).
        if (Views.Views.Count > 0)
        {
            _policed = [.. _policed.Select(x => x.ReadBy(Views.Views))];
        }
    }

    private ResolvedViews ViewsOf(NameIndex? names)
    {
        var declared = _files
            .SelectMany(x => x.Views, (schema, view) => new DeclaredView(schema, view))
            .ToList();

        return declared.Count == 0
            ? ResolvedViews.None
            : new ViewResolution(
                this,
                names,
                (view, found, namesWithheldType) =>
                {
                    var module = view.Schema.ModuleName;

                    _tables[found.Name][module] = _tables[found.Name]
                        [module]
                        .With(found, namesWithheldType);
                }
            ).Resolve(declared);
    }

    // Every one of them: which count is known only once the declaration that counts is.
    private void Keep(string module, string element, IReadOnlyList<ListPosition> positions)
    {
        if (!_positions.TryGetValue((module, element), out var kept))
        {
            kept = [];
            _positions[(module, element)] = kept;
        }

        kept.AddRange(positions);
    }

    private void Add(ProjectEntity declared)
    {
        if (declared.Model.IsTemplate)
        {
            _templates[(declared.Module, declared.Model.Name)] = declared;

            return;
        }

        TablesNamed(declared.Model.Name)[declared.Module] = declared;
    }

    // Those of the name by their modules, kept from the first that asks.
    private SortedDictionary<string, ProjectEntity> TablesNamed(string name)
    {
        if (_tables.TryGetValue(name, out var known))
        {
            return known;
        }

        var added = new SortedDictionary<string, ProjectEntity>(System.StringComparer.Ordinal);
        _tables.Add(name, added);

        return added;
    }

    /// <summary>Gathers the entities, and then gives each view its members (099).</summary>
    /// <param name="schemas">The schemas of every file, each entity declared once.</param>
    /// <param name="settings">The settings of the project.</param>
    /// <param name="defaultFunctions">See <see cref="DefaultFunctions"/>; null for those of <see cref="Functions"/>.</param>
    /// <param name="names">Told what the queries of the views name (099); null where nobody asks.</param>
    /// <param name="hasNoSession">See <see cref="HasNoSession"/>.</param>
    /// <param name="viewsAloneCall">
    /// Whether the queries of the views alone find <see cref="Functions"/>, and what is planned over these entities has none.
    /// </param>
    /// <param name="withheld">See <see cref="Withheld"/>; null where nothing is generated.</param>
    public static ProjectEntities Of(
        IEnumerable<SchemaModel> schemas,
        ProjectSettings settings,
        FunctionLookup? defaultFunctions = null,
        NameIndex? names = null,
        bool hasNoSession = false,
        bool viewsAloneCall = false,
        WithheldDeclarations? withheld = null
    )
    {
        var entities = new ProjectEntities([.. schemas], settings, defaultFunctions, withheld)
        {
            Names = names,
        };

        entities.ResolveViews(names);

        if (viewsAloneCall)
        {
            entities.Functions = new ProjectFunctions([], settings.Database, rows: null);
        }

        // After the views, which are planned as those of the application are.
        entities.HasNoSession = hasNoSession;

        return entities;
    }

    // A list whose elements the declaration that is ignored refers to, and not this one, fills nothing of this one.
    private static bool IsOf(
        ListPosition position,
        EntityModel counted,
        ReferenceTargets targets
    ) =>
        PositionMember.CanKeep(position.Member, counted, targets.LookupFor(counted))
        && counted.References.Any(x =>
            x.Name == position.Owner.Name && x.TargetEntity == position.Owner.TargetEntity
        );

    private static HashSet<string> HomonymsOf(IEnumerable<SchemaModel> files) =>
        new(
            files
                .SelectMany(
                    x => x.Declared,
                    (schema, entity) => (schema.ModuleName, Entity: entity)
                )
                .Where(x => !x.Entity.IsTemplate)
                .GroupBy(x => x.Entity.Name, System.StringComparer.Ordinal)
                .Where(x => x.Select(d => d.ModuleName).Distinct().Count() > 1)
                .Select(x => x.Key),
            System.StringComparer.Ordinal
        );
}
