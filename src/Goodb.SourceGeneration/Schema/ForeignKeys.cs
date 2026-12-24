using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The foreign keys of an entity's table (024).</summary>
internal static class ForeignKeys
{
    // PostgreSQL cuts a longer name, so two that differ only past this would be one name.
    private const int NameBytes = 63;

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
                    Name(table, column),
                    column,
                    new TableRef(schema, targetTable),
                    NamingConventions.Resolve(key.Name, key.NameOverride, convention)
                )
            );
        }

        return result;
    }

    // A name that does not fit keeps its beginning, and a hash of the whole of it takes the place of its end.
    private static string Name(string table, string column)
    {
        var name = $"{table}_{column}_fkey";

        if (Encoding.UTF8.GetByteCount(name) <= NameBytes)
        {
            return name;
        }

        var suffix = "_" + Hash(name) + "_fkey";
        var length = Math.Min(name.Length, NameBytes - suffix.Length);

        while (
            Encoding.UTF8.GetByteCount(name.Substring(0, length)) > NameBytes - suffix.Length
            || char.IsHighSurrogate(name[length - 1])
        )
        {
            length--;
        }

        return name.Substring(0, length) + suffix;
    }

    // FNV-1a: the same in every build, which string.GetHashCode is not.
    private static string Hash(string name)
    {
        var hash = 2166136261u;

        foreach (var value in Encoding.UTF8.GetBytes(name))
        {
            hash = unchecked((hash ^ value) * 16777619u);
        }

        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }
}
