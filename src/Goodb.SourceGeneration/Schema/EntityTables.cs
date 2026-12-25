using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The one place that says what table an entity is.</summary>
internal static class EntityTables
{
    /// <summary>The table of <paramref name="entity"/>, of a module whose database schema is <paramref name="schema"/>.</summary>
    public static TableRef Of(EntityModel entity, string schema, NamingConvention convention) =>
        new(
            schema,
            NamingConventions.Resolve(entity.Name, entity.NameOverride, convention),
            IsNameExplicit: !string.IsNullOrEmpty(entity.NameOverride)
        );
}
