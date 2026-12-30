using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A property of an entity that holds a column of its primary key.</summary>
/// <param name="Name">The C# name, which the member of the key type has too.</param>
/// <param name="ClrType">Its type, with <c>?</c> for a member that was declared optional.</param>
/// <param name="DslType">The GoodbQL type of the column.</param>
/// <param name="Column">The column.</param>
internal sealed record KeyProperty(string Name, string ClrType, string DslType, string Column)
{
    /// <summary>The PostgreSQL column type of the key column, or null (044).</summary>
    public DatabaseColumnType? ColumnType { get; init; }

    /// <summary>The stored SQL type of this key part.</summary>
    public StoredType Stored => StoredType.Of(DslType, ColumnType);

    /// <summary>The C# type of the user that the value has (045), or null.</summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>The declared entity member that produces this key part, or null.</summary>
    public string? Member { get; init; }
}

/// <summary>The properties of an entity that are its primary key, in the order of the key (040).</summary>
internal static class EntityKeyProperties
{
    /// <summary>The name of the type of a composite key.</summary>
    public static string TypeName(string entity) => entity + "Key";

    public static string ClrType(string dslType) =>
        TypeMap.TryMap(dslType, out var clr) ? clr : "global::System.Guid";

    /// <summary>None without a key that the class is equal by.</summary>
    public static IReadOnlyList<KeyProperty> Of(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        if (EntityColumns.SingleKey(entity) is { } single)
        {
            return
            [
                new KeyProperty(
                    Naming.ToPascalCase(single.Name),
                    single.IsNullable ? single.ClrType + "?" : single.ClrType,
                    single.DslType,
                    EntityColumns.ValueColumn(single, convention)
                )
                {
                    ColumnType = single.ColumnType,
                    CSharp = single.CSharp,
                    Member = single.Name,
                },
            ];
        }

        if (!EntityColumns.HasCompositeKey(entity))
        {
            return [];
        }

        return Of(entity, targets.KeyOf(entity, convention));
    }

    /// <summary>The properties of the composite key of <paramref name="entity"/>.</summary>
    public static IReadOnlyList<KeyProperty> Of(EntityModel entity, EntityKey key)
    {
        return [.. key.Columns.Select(x => Property(x))];

        KeyProperty Property(KeyColumn column)
        {
            // A value of the key keeps its own C# type, which a scalar or a collection may spell otherwise.
            var declared =
                column.Path.Count == 1
                    ? entity.Properties.FirstOrDefault(x => x.Name == column.Path[0])
                    : null;

            return new KeyProperty(
                column.Property,
                declared?.ClrType ?? column.CSharp?.TypeName ?? ClrType(column.DslType),
                column.DslType,
                column.Column
            )
            {
                ColumnType = column.ColumnType,
                CSharp = column.CSharp,
                Member = column.Path.Count > 0 ? column.Path[0] : null,
            };
        }
    }
}
