using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A model as the database it is.</summary>
/// <param name="Schemas">The database schemas of the tables, each once.</param>
/// <param name="Tables">The table of each entity that has one, in the order of the model, with its entity named.</param>
internal sealed record DatabaseTables(
    IReadOnlyList<CreateSchemaStatement> Schemas,
    IReadOnlyList<CreateTableStatement> Tables
);

/// <summary>
/// The one lowering of a model to tables, whatever the model was read from. The model must have been validated.
/// </summary>
internal static class DatabaseLowering
{
    public static DatabaseTables Lower(
        IReadOnlyList<SchemaModel> modules,
        NamingConvention convention
    )
    {
        var tables = modules.SelectMany(x => TablesOf(x, convention)).ToList();

        var schemas = tables
            .Select(x => x.Table.Schema!)
            .Distinct(System.StringComparer.Ordinal)
            .Select(x => new CreateSchemaStatement(x))
            .ToList();

        return new DatabaseTables(schemas, tables);
    }

    /// <summary>
    /// The entities of a module that have a table, in the order of the tables. An abstract entity is a template: its
    /// members are in the entities that extend it.
    /// </summary>
    public static IEnumerable<EntityModel> Tabled(SchemaModel module) =>
        module.Entities.Where(x => !x.IsAbstract);

    // A reference reaches only the entities that its module declares.
    private static IEnumerable<CreateTableStatement> TablesOf(
        SchemaModel module,
        NamingConvention convention
    )
    {
        // The module is a database schema (FR-045); its name follows the convention.
        var schema = NamingConventions.Resolve(module.ModuleName, null, convention);

        return Tabled(module)
            .Select(entity =>
                TableLowering.BuildCreateTable(entity, schema, convention, module.Entities) with
                {
                    Entity = $"{module.ModuleName}.{entity.Name}",
                }
            );
    }
}
