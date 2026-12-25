using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The one place that says what table an entity is.</summary>
internal static class EntityTables
{
    /// <summary>
    /// The table of <paramref name="entity"/>: in the schema that <c>@table</c> or <c>@schema</c> gives the entity or its module,
    /// or else in <paramref name="schema"/>, the one derived from the name of the module.
    /// </summary>
    public static TableRef Of(EntityModel entity, string schema, NamingConvention convention) =>
        new(
            entity.SchemaOverride ?? schema,
            NameOf(entity, convention),
            IsNameExplicit: !string.IsNullOrEmpty(entity.NameOverride)
        );

    /// <summary>The name of the table alone, from which the names of its constraints are derived.</summary>
    public static string NameOf(EntityModel entity, NamingConvention convention) =>
        NamingConventions.Resolve(entity.Name, entity.NameOverride, convention);
}
