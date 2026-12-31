using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What the entity declarations of every file say together: a module declares an entity once. An abstract entity is
/// not counted, since each file that extends it has to declare it.
/// </summary>
internal static class EntityDeclarations
{
    /// <summary>What the declarations of every file say wrong together.</summary>
    public static IEnumerable<DiagnosticInfo> Clashes(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    ) =>
        ClashesInTheDatabase(schemas, settings.Naming, settings.Database)
            .Concat(SharingAType(schemas, settings))
            .Concat(RecordsOfSeveralNamespaces(schemas, settings))
            .Concat(RecordsNamedAsAnEntity(schemas, settings))
            .Concat(KeyTypeCollisionRules.Diagnostics(schemas, settings))
            .Concat(GeneratedNameRules.Clashes(schemas, settings).Select(x => x.Diagnostic));

    /// <summary>
    /// What the declarations of every file say wrong together of the database alone, whatever types are generated for
    /// them: what a migration has to know.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> ClashesInTheDatabase(
        IReadOnlyList<SchemaModel> schemas,
        NamingConvention convention,
        TargetDatabase database
    ) =>
        Repeated(schemas)
            .Concat(DisagreeingOnSchema(schemas))
            .Concat(SharingATable(schemas, convention, database))
            .Concat(DifferingInCaseAlone(schemas, convention, database))
            .Concat(RelationNameRules.Problems(schemas, convention, database))
            .Concat(ProjectExtensions.Clashes(schemas));

    /// <summary>
    /// ORM013 for each entity a module declares more than once, naming the files; ORM432 where one declaration is of an
    /// external entity and another is not (049).
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Repeated(IEnumerable<SchemaModel> schemas) =>
        Concrete(schemas)
            .GroupBy(x => (x.Schema.ModuleName, x.Entity.Name))
            .Where(x => x.Count() > 1)
            .Select(x => new DiagnosticInfo(
                !x.Any(d => d.Entity.IsView)
                && x.Select(d => d.Entity.IsExternal).Distinct().Count() > 1
                    ? DiagnosticDescriptors.ExternalAndManaged
                    : DiagnosticDescriptors.DuplicateEntity,
                NameOf(x.Last()),
                new EquatableArray<string>([
                    x.Key.Name,
                    x.Key.ModuleName,
                    string.Join(
                        " and ",
                        x.Select(d => $"'{d.Schema.FilePath}'{WordOf(d.Entity, x)}")
                    ),
                    x.All(d => d.Entity.IsView) ? "View"
                    : x.Any(d => d.Entity.IsView) ? "Name"
                    : "Entity",
                ])
            ));

    // What a file declares the name as, where the declarations are not all of one kind (099).
    private static string WordOf(
        EntityModel entity,
        IEnumerable<(SchemaModel Schema, EntityModel Entity)> declarations
    ) =>
        declarations.Select(x => x.Entity.IsView).Distinct().Count() == 1 ? string.Empty
        : entity.IsView ? " as 'view'"
        : " as 'entity'";

    /// <summary>
    /// ORM100 for each module whose files do not give it one database schema. A file says something when it declares
    /// a table or writes <c>@schema</c>.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> DisagreeingOnSchema(
        IEnumerable<SchemaModel> schemas
    ) =>
        schemas
            .Where(x =>
                x.ModuleSchema is not null
                || x.Entities.Any(e => !e.IsTemplate)
                || x.Views.Count > 0
            )
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .GroupBy(x => x.ModuleName)
            .Where(x => x.Select(d => d.ModuleSchema).Distinct().Count() > 1)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.ModuleSchemaDisagreement,
                FileOf(x.Last()),
                new EquatableArray<string>([
                    x.Key,
                    string.Join(
                        " and ",
                        x.Select(d =>
                            d.ModuleSchema is { } named
                                ? $"@schema(\"{named}\") in '{d.FilePath}'"
                                : $"none in '{d.FilePath}'"
                        )
                    ),
                ])
            ));

    /// <summary>
    /// ORM013 for entities that become one table on either database. On SQLite, which has no schemas, a table is named
    /// <c>{schema}.{entity}</c> unless <c>@table</c> names it, and the case of ASCII letters is ignored; on
    /// PostgreSQL it is its schema and its name, as far as PostgreSQL keeps it.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> SharingATable(
        IEnumerable<SchemaModel> schemas,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        var tables = Tables(schemas, convention);

        var onSqlite = tables
            .Where(_ => !database.IsPostgreSqlAlone())
            .GroupBy(x => SqliteRenderer.TableName(x.Table), SqliteNameComparer.Instance)
            .Where(x => x.Count() > 1)
            .ToList();

        // Those that clash on SQLite too are told once.
        var onPostgreSqlAlone = tables
            .Where(_ => !database.IsSqliteAlone())
            .GroupBy(x => TableKeys.OnPostgreSql(x.Table))
            .Where(x => x.Count() > 1)
            .Where(x => !onSqlite.Any(clash => !x.Except(clash).Any()));

        return onSqlite
            .Select(x => Shared(DiagnosticDescriptors.SharedTableName, x, x.Key))
            .Concat(
                onPostgreSqlAlone.Select(x =>
                    Shared(
                        DiagnosticDescriptors.SharedSchemaTableName,
                        x,
                        $"{x.Key.Schema}.{x.Key.Name}"
                    )
                )
            );
    }

    /// <summary>
    /// ORM131 for entities of one module whose names differ in case alone and whose tables do not: the files
    /// generated for them would have one name.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> DifferingInCaseAlone(
        IEnumerable<SchemaModel> schemas,
        NamingConvention convention,
        TargetDatabase database
    ) =>
        Tables(schemas, convention)
            .GroupBy(x => GeneratedFileKey(x.Schema, x.Entity))
            .Where(x => x.Count() > 1)
            // One table for two of them is ORM013.
            .Where(x => AreApart(x.Select(d => d.Table), database))
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.EntitiesDifferingInCase,
                NameOf(x.Last()),
                new EquatableArray<string>([
                    string.Join(" and ", x.Select(d => $"'{d.Entity.Name}'")),
                    x.First().Schema.ModuleName,
                ])
            ));

    // Whether each has a table of its own on the databases of the project.
    private static bool AreApart(IEnumerable<TableRef> tables, TargetDatabase database)
    {
        var all = tables.ToList();

        var distinct = database.IsPostgreSqlAlone()
            ? all.Select(TableKeys.OnPostgreSql).Distinct().Count()
            : all.Select(SqliteRenderer.TableName).Distinct(SqliteNameComparer.Instance).Count();

        return distinct == all.Count;
    }

    /// <summary>
    /// ORM131 for entities of two modules that become one C# type, as those of <c>app_x</c> and <c>appX</c> in one
    /// folder.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> SharingAType(
        IEnumerable<SchemaModel> schemas,
        ProjectSettings settings
    ) =>
        OfOneType(schemas, settings)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.RepeatedTypeName,
                NameOf(x.Last()),
                new EquatableArray<string>([
                    x.Key.Name,
                    $"the entity of module '{x.First().Schema.ModuleName}'",
                    $"that of module '{x.Last().Schema.ModuleName}'",
                ])
            ));

    /// <summary>The entities that are not generated, as another module has given their type (#251).</summary>
    public static IEnumerable<WithheldType> SecondOfAType(
        IEnumerable<SchemaModel> schemas,
        ProjectSettings settings
    ) =>
        OfOneType(schemas, settings)
            .SelectMany(x => x.Skip(1))
            .Select(x => new WithheldType(
                DeclaredTypeKind.Entity,
                x.Schema.FilePath,
                x.Entity.Name
            ));

    private static IEnumerable<
        IGrouping<(string Namespace, string Name), (SchemaModel Schema, EntityModel Entity)>
    > OfOneType(IEnumerable<SchemaModel> schemas, ProjectSettings settings) =>
        Concrete(schemas)
            .GroupBy(x => (x.Schema.ModuleName, x.Entity.Name))
            .Select(x => x.First())
            .GroupBy(x =>
                (
                    Namespace: settings.NamespaceOf(x.Schema.FilePath, x.Schema.ModuleName),
                    x.Entity.Name
                )
            )
            .Where(x => x.Count() > 1);

    /// <summary>
    /// ORM131 for two records of one module in two namespaces (048): a unit names a record by its module, so it could
    /// not tell which of them it means. Those of one namespace are two types of one name, which is reported there.
    /// </summary>
    private static IEnumerable<DiagnosticInfo> RecordsOfSeveralNamespaces(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    ) =>
        schemas
            .SelectMany(x =>
                x.Records.Select(item =>
                    (
                        x.ModuleName,
                        item.Name,
                        item.Location,
                        Namespace: settings.NamespaceOf(x.FilePath, x.ModuleName)
                    )
                )
            )
            .OrderBy(x => x.Namespace, System.StringComparer.Ordinal)
            .GroupBy(x => (x.ModuleName, x.Name))
            .Where(x => x.Select(d => d.Namespace).Distinct().Count() > 1)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.RepeatedTypeName,
                x.Last().Location,
                new EquatableArray<string>([
                    x.Key.Name,
                    $"the record of module '{x.Key.ModuleName}' in {x.First().Namespace}",
                    $"that in {x.Last().Namespace}",
                ])
            ));

    /// <summary>
    /// ORM131 for a record and an entity of one module in two namespaces (055): a parameter of that name could be either.
    /// Those of one namespace are two types of one name, which is reported there.
    /// </summary>
    private static IEnumerable<DiagnosticInfo> RecordsNamedAsAnEntity(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    ) =>
        from schema in schemas
        from item in schema.Records
        let own = settings.NamespaceOf(schema.FilePath, schema.ModuleName)
        let taken = schemas
            .Where(x =>
                x.ModuleName == schema.ModuleName
                && x.Entities.Concat(x.Views).Any(e => e.Name == item.Name)
            )
            .Select(x => settings.NamespaceOf(x.FilePath, x.ModuleName))
            .FirstOrDefault(x => x != own)
        where taken is not null
        select new DiagnosticInfo(
            DiagnosticDescriptors.RepeatedTypeName,
            item.Location,
            new EquatableArray<string>([
                item.Name,
                $"the entity of module '{schema.ModuleName}' in {taken}",
                $"the record in {own}",
            ])
        );

    // The table of each entity of a module, taken once from the files that declare it.
    private static List<(SchemaModel Schema, EntityModel Entity, TableRef Table)> Tables(
        IEnumerable<SchemaModel> schemas,
        NamingConvention convention
    ) =>
        Concrete(schemas)
            .GroupBy(x => (x.Schema.ModuleName, x.Entity.Name))
            .Select(x => x.First())
            .SelectMany(x =>
                CollectionTables.Of(x.Entity).Prepend(x.Entity).Select(e => (x.Schema, Entity: e))
            )
            .Select(x =>
                (
                    x.Schema,
                    x.Entity,
                    Table: EntityTables.Of(
                        x.Entity,
                        EntityTables.SchemaOf(x.Schema, convention),
                        convention
                    )
                )
            )
            .ToList();

    // File names are compared without regard to case.
    private static (string Module, string Entity) GeneratedFileKey(
        SchemaModel schema,
        EntityModel entity
    ) => (schema.ModuleName.ToUpperInvariant(), entity.Name.ToUpperInvariant());

    private static DiagnosticInfo Shared(
        DiagnosticDescriptor descriptor,
        IEnumerable<(SchemaModel Schema, EntityModel Entity, TableRef Table)> entities,
        string table
    ) =>
        new(
            descriptor,
            NameOf(entities.Last()),
            new EquatableArray<string>([
                string.Join(
                    " and ",
                    entities.Select(d =>
                        $"'{d.Entity.Name}' of module '{d.Schema.ModuleName}' ('{d.Schema.FilePath}')"
                    )
                ),
                table,
            ])
        );

    /// <summary>
    /// The schemas, in the order given, with only the first declaration of each entity by file path, whatever the
    /// case of its name: what code is generated from, so that a repeated one does not take the generator down.
    /// </summary>
    public static IEnumerable<SchemaModel> FirstOfEach(IEnumerable<SchemaModel> schemas)
    {
        var declared = new HashSet<(string, string)>();

        return schemas
            .Select((schema, position) => (Schema: schema, Position: position))
            .OrderBy(x => x.Schema.FilePath, System.StringComparer.Ordinal)
            .Select(x => (Schema: Without(x.Schema, declared), x.Position))
            .OrderBy(x => x.Position)
            .Select(x => x.Schema)
            .ToList();
    }

    // Adds what it keeps to what is already declared. ToLookup asks once for each entity, in order.
    private static SchemaModel Without(SchemaModel schema, HashSet<(string, string)> declared)
    {
        var isKept = schema.Entities.ToLookup(x =>
            x.IsTemplate || declared.Add(GeneratedFileKey(schema, x))
        );

        return schema with
        {
            Views = new EquatableArray<EntityModel>([
                .. schema.Views.Where(x => declared.Add(GeneratedFileKey(schema, x))),
            ]),
            Entities = new EquatableArray<EntityModel>([.. isKept[true]]),
            Repeated = new EquatableArray<EntityModel>([.. schema.Repeated, .. isKept[false]]),
        };
    }

    private static LocationInfo NameOf((SchemaModel Schema, EntityModel Entity) declared) =>
        declared.Entity.NameLocation ?? FileOf(declared.Schema);

    private static LocationInfo NameOf(
        (SchemaModel Schema, EntityModel Entity, TableRef Table) declared
    ) => NameOf((declared.Schema, declared.Entity));

    // The module of a file, or its first entity where it names none.
    public static LocationInfo FileOf(SchemaModel schema) =>
        schema.ModuleLocation
        ?? schema.Entities.Select(x => x.NameLocation).FirstOrDefault(x => x is not null)
        ?? new LocationInfo(schema.FilePath, default, default);

    private static IEnumerable<(SchemaModel Schema, EntityModel Entity)> Concrete(
        IEnumerable<SchemaModel> schemas
    ) =>
        schemas
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .SelectMany(
                x => x.Entities.Concat(x.Views),
                (schema, entity) => (Schema: schema, Entity: entity)
            )
            .Where(x => !x.Entity.IsTemplate);
}
