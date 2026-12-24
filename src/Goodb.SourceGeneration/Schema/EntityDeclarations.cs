using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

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
                Location: null,
                new EquatableArray<string>([
                    x.Key.Name,
                    x.Key.ModuleName,
                    string.Join(" and ", x.Select(d => $"'{d.Schema.FilePath}'")),
                ])
            ));

    /// <summary>
    /// ORM013 for entities that become one table on SQLite, which has no schemas: its table is named
    /// <c>{module}_{entity}</c>, and it ignores case.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> SharingATable(
        IEnumerable<SchemaModel> schemas,
        NamingConvention convention
    ) =>
        Concrete(FirstOfEach(schemas))
            .GroupBy(
                x =>
                    NamingConventions.Resolve(x.Schema.ModuleName, null, convention)
                    + "_"
                    + NamingConventions.Resolve(x.Entity.Name, x.Entity.NameOverride, convention),
                System.StringComparer.OrdinalIgnoreCase
            )
            .Where(x => x.Count() > 1)
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.SharedTableName,
                Location: null,
                new EquatableArray<string>([
                    string.Join(
                        " and ",
                        x.Select(d =>
                            $"'{d.Entity.Name}' of module '{d.Schema.ModuleName}' ('{d.Schema.FilePath}')"
                        )
                    ),
                    x.Key,
                ])
            ));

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

    private static SchemaModel Without(SchemaModel schema, HashSet<(string, string)> declared) =>
        schema with
        {
            Entities = new EquatableArray<EntityModel>([
                .. schema.Entities.Where(x =>
                    x.IsAbstract || declared.Add((schema.ModuleName, x.Name))
                ),
            ]),
        };

    private static IEnumerable<(SchemaModel Schema, EntityModel Entity)> Concrete(
        IEnumerable<SchemaModel> schemas
    ) =>
        schemas
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .SelectMany(x => x.Entities, (schema, entity) => (Schema: schema, Entity: entity))
            .Where(x => !x.Entity.IsAbstract);
}
