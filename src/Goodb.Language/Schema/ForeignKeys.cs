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
    /// One for each to-one reference, named <c>{table}_{column}_fkey</c> (shortened past 63 bytes). A reference only
    /// reaches the entities <paramref name="declared"/> in its module; one that reaches none, or one without a key of a
    /// single member, throws: without its key the column would have a type that nobody chose.
    /// </summary>
    public static IReadOnlyList<ForeignKeyDef> Of(
        EntityModel entity,
        IEnumerable<EntityModel> declared,
        string schema,
        NamingConvention convention
    )
    {
        var table = EntityTables.NameOf(entity, convention);
        var result = new List<ForeignKeyDef>();

        foreach (var reference in EntityColumns.ToOne(entity))
        {
            var target =
                declared.FirstOrDefault(x => !x.IsAbstract && x.Name == reference.TargetEntity)
                ?? throw new System.InvalidOperationException(
                    $"'{entity.Name}.{reference.Name}' refers to '{reference.TargetEntity}', which has no table in its module."
                );

            var key =
                EntityColumns.SingleKey(target)
                ?? throw new System.InvalidOperationException(
                    $"'{entity.Name}.{reference.Name}' refers to '{target.Name}', which has no key of one member."
                );

            var column = EntityColumns.ForeignKeyColumn(reference, convention);

            result.Add(
                new ForeignKeyDef(
                    NameOf(table, column),
                    column,
                    EntityTables.Of(target, schema, convention),
                    EntityColumns.ValueColumn(key, convention)
                )
            );
        }

        return result;
    }

    /// <summary>The name of the foreign key of each to-one reference of an entity, with the member.</summary>
    public static IEnumerable<(string Name, string Member)> Named(
        EntityModel entity,
        NamingConvention convention
    )
    {
        var table = EntityTables.NameOf(entity, convention);

        return EntityColumns
            .ToOne(entity)
            .Select(x => (NameOf(table, EntityColumns.ForeignKeyColumn(x, convention)), x.Name));
    }

    private static string NameOf(string table, string column) =>
        ConstraintNames.Of($"{table}_{column}", "fkey");
}
