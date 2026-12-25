using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What the entity declarations of every file say together: a module declares an entity once. An abstract entity is
/// not counted, since each file that extends it has to declare it.
/// </summary>
internal static class EntityDeclarations
{
    /// <summary>ORM013 for each entity a module declares more than once, naming the files.</summary>
    public static IEnumerable<DiagnosticInfo> Repeated(IEnumerable<SchemaModel> schemas) =>
        Concrete(schemas)
            .GroupBy(x => (x.Schema.ModuleName, x.Entity.Name))
            .Where(x => x.Count() > 1)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.DuplicateEntity,
                FileOf(x.Last().Schema),
                new EquatableArray<string>([
                    x.Key.Name,
                    x.Key.ModuleName,
                    string.Join(" and ", x.Select(d => $"'{d.Schema.FilePath}'")),
                ])
            ));

    /// <summary>
    /// ORM100 for each module whose files do not give it one database schema. A file says something when it declares
    /// a table or writes <c>@schema</c>.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> DisagreeingOnSchema(
        IEnumerable<SchemaModel> schemas
    ) =>
        schemas
            .Where(x => x.ModuleSchema is not null || x.Entities.Any(e => !e.IsAbstract))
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
    /// <c>{schema}.{entity}</c> unless <c>@schema</c> names it, and the case of ASCII letters is ignored; on
    /// PostgreSQL it is its schema and its name.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> SharingATable(
        IEnumerable<SchemaModel> schemas,
        NamingConvention convention
    )
    {
        var tables = Concrete(FirstOfEach(schemas))
            .Select(x =>
                (
                    x.Schema,
                    x.Entity,
                    Table: EntityTables.Of(
                        x.Entity,
                        NamingConventions.Resolve(x.Schema.ModuleName, null, convention),
                        convention
                    )
                )
            )
            .ToList();

        var onSqlite = tables
            .GroupBy(x => SqliteRenderer.TableName(x.Table), SqliteNameComparer.Instance)
            .Where(x => x.Count() > 1)
            .ToList();

        // Those that clash on SQLite too are told once.
        var onPostgreSqlAlone = tables
            .GroupBy(x => (x.Table.Schema, x.Table.Name))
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

    private static DiagnosticInfo Shared(
        DiagnosticDescriptor descriptor,
        IEnumerable<(SchemaModel Schema, EntityModel Entity, TableRef Table)> entities,
        string table
    ) =>
        new(
            descriptor,
            FileOf(entities.Last().Schema),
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
    /// The schemas, in the order given, with only the first declaration of each entity by file path: what code is
    /// generated from, so that a repeated one does not take the generator down.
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

    // Adds what it keeps to what is already declared.
    private static SchemaModel Without(SchemaModel schema, HashSet<(string, string)> declared)
    {
        var kept = new List<EntityModel>();

        foreach (var entity in schema.Entities)
        {
            if (entity.IsAbstract || declared.Add((schema.ModuleName, entity.Name)))
            {
                kept.Add(entity);
            }
        }

        return schema with
        {
            Entities = new EquatableArray<EntityModel>([.. kept]),
        };
    }

    private static LocationInfo FileOf(SchemaModel schema) =>
        new(schema.FilePath, default, default);

    private static IEnumerable<(SchemaModel Schema, EntityModel Entity)> Concrete(
        IEnumerable<SchemaModel> schemas
    ) =>
        schemas
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .SelectMany(x => x.Entities, (schema, entity) => (Schema: schema, Entity: entity))
            .Where(x => !x.Entity.IsAbstract);
}
