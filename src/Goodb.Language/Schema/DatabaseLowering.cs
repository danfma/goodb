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

/// <summary>An entity and the table it is.</summary>
internal sealed record EntityTable(EntityModel Entity, CreateTableStatement Table);

/// <summary>
/// The one lowering of a model to tables, whatever the model was read from. Each module must have passed the rules of a
/// schema file, and hold every entity its references reach: what is missing throws, and is never left out of a table.
/// </summary>
internal static class DatabaseLowering
{
    public static DatabaseTables Lower(
        IReadOnlyList<SchemaModel> modules,
        NamingConvention convention
    )
    {
        // What a replay gives is not yet linked: a reference of it may be written with the module of its target (049).
        var linked = ModuleFunctions.Called(
            modules.Any(x => x.Entities.Any(e => e.Module is null))
                ? SchemaLinker.Link(modules, convention)
                : modules
        );

        var tables = linked.SelectMany(x => TablesOf(x, convention).Select(t => t.Table)).ToList();

        var schemas = tables
            .Select(x => x.Table.Schema!)
            .Distinct(System.StringComparer.Ordinal)
            .Select(x => new CreateSchemaStatement(x))
            .ToList();

        return new DatabaseTables(schemas, tables);
    }

    /// <summary>
    /// The table of each entity of a module that has one, in the order of the model, followed by those of its
    /// collections. An abstract entity is a template: its members are in the entities that extend it. A reference reaches
    /// the entities of the module and those that it holds as reached.
    /// </summary>
    public static IEnumerable<EntityTable> TablesOf(
        SchemaModel module,
        NamingConvention convention
    ) => TablesOf(module, ReferenceTargets.Of(module.Reachable), convention);

    /// <summary>
    /// <see cref="TablesOf(SchemaModel, NamingConvention)"/> for who also reads the <paramref name="targets"/> of the
    /// module, which are then built once.
    /// </summary>
    public static IEnumerable<EntityTable> TablesOf(
        SchemaModel module,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var schema = EntityTables.SchemaOf(module, convention);

        return CollectionTables
            .Beside(module.Entities.Where(x => !x.IsTemplate))
            .Select(entity => new EntityTable(
                entity,
                TableLowering.BuildCreateTable(
                    entity,
                    schema,
                    convention,
                    targets,
                    module.Sessions,
                    DeclaredFunctions.Of(module)
                ) with
                {
                    Entity = $"{module.ModuleName}.{entity.Name}",
                    IsExternal = entity.IsExternal,
                }
            ));
    }
}
