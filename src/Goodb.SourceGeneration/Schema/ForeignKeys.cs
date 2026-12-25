using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The foreign keys of an entity's table (024).</summary>
internal static class ForeignKeys
{
    /// <summary>
    /// One for each to-one reference whose target has a table and a single-column key, named
    /// <c>{table}_{column}_fkey</c> (shortened past 63 bytes). A reference only reaches the entities
    /// <paramref name="declared"/> in its file.
    /// </summary>
    public static IReadOnlyList<ForeignKeyDef> Of(
        EntityModel entity,
        IEnumerable<EntityModel> declared,
        string schema,
        NamingConvention convention
    )
    {
        var table = NamingConventions.Resolve(entity.Name, entity.NameOverride, convention);
        var result = new List<ForeignKeyDef>();

        foreach (var reference in EntityColumns.ToOne(entity))
        {
            var target = declared.FirstOrDefault(x =>
                !x.IsAbstract && x.Name == reference.TargetEntity
            );

            if (target is null || EntityColumns.SingleKey(target) is not { } key)
            {
                continue;
            }

            var column = EntityColumns.ForeignKeyColumn(reference, convention);

            var targetTable = NamingConventions.Resolve(
                target.Name,
                target.NameOverride,
                convention
            );

            result.Add(
                new ForeignKeyDef(
                    ConstraintNames.Of($"{table}_{column}", "fkey"),
                    column,
                    new TableRef(schema, targetTable),
                    NamingConventions.Resolve(key.Name, key.NameOverride, convention)
                )
            );
        }

        return result;
    }
}
