using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The one place that says what table an entity is.</summary>
internal static class EntityTables
{
    /// <summary>
    /// The table of <paramref name="entity"/>: in the schema that its <c>@table</c> gives, or else in
    /// <paramref name="schema"/>, the one of its module (<see cref="SchemaOf(SchemaModel, NamingConvention)"/>).
    /// </summary>
    public static TableRef Of(EntityModel entity, string schema, NamingConvention convention) =>
        new(
            entity.SchemaOverride ?? schema,
            NameOf(entity, convention),
            IsNameExplicit: !string.IsNullOrEmpty(entity.NameOverride)
        );

    /// <summary>
    /// The database schema of a module: the one its <c>@schema</c> gives, as written, or else its name under the
    /// convention (FR-045).
    /// </summary>
    public static string SchemaOf(SchemaModel module, NamingConvention convention) =>
        SchemaOf(module.ModuleName, module.ModuleSchema, convention);

    /// <summary>The same, of a module given by its name and its <c>@schema</c>.</summary>
    public static string SchemaOf(string module, string? schema, NamingConvention convention) =>
        schema ?? NamingConventions.Resolve(module, null, convention);

    /// <summary>
    /// The schema of the module that declares <paramref name="entity"/> (049), or <paramref name="otherwise"/> where the
    /// entities of one module stand alone.
    /// </summary>
    public static string SchemaOf(
        EntityModel entity,
        string otherwise,
        NamingConvention convention
    ) =>
        entity.Module is { } module ? SchemaOf(module, entity.ModuleSchema, convention) : otherwise;

    /// <summary>The name of the table alone, from which the names of its constraints are derived.</summary>
    public static string NameOf(EntityModel entity, NamingConvention convention) =>
        NamingConventions.Resolve(entity.Name, entity.NameOverride, convention);
}
