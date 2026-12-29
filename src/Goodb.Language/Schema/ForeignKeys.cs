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
    /// One for each to-one reference and one for each <c>@foreign_key</c> (076) that no kept column holds, named
    /// <c>{table}_{column}_fkey</c> (shortened past 63 bytes). A reference only reaches the entities of
    /// <paramref name="targets"/>; one that reaches none, or one without a key, throws: without its key the column would
    /// have a type that nobody chose.
    /// </summary>
    public static IReadOnlyList<ForeignKeyDef> Of(
        EntityModel entity,
        ReferenceTargets targets,
        string schema,
        NamingConvention convention
    )
    {
        var table = EntityTables.NameOf(entity, convention);
        var result = new List<ForeignKeyDef>();

        foreach (var reference in EntityColumns.ToOne(entity))
        {
            var target =
                targets.Target(reference)
                ?? throw new System.InvalidOperationException(
                    $"'{entity.Name}.{reference.Name}' refers to '{reference.TargetEntity}', which has no table."
                );

            if (targets.KeyOf(target, convention).Problem != KeyProblem.None)
            {
                throw new System.InvalidOperationException(
                    $"'{entity.Name}.{reference.Name}' refers to '{target.Name}', which has no key that it can hold."
                );
            }

            var columns = targets.ColumnsOf(entity, reference, convention);

            var targetTable = EntityTables.Of(
                target,
                // One of another module is in the schema of that module (049).
                target.Module == entity.Module
                    ? schema
                    : EntityTables.SchemaOf(target, schema, convention),
                convention
            );

            result.Add(DefinitionOf(entity, table, reference, columns, targetTable));
        }

        result.AddRange(
            entity
                .ForeignKeys.Where(x => x.Held is null)
                .Select(x =>
                    ForeignKeySides.Definition(entity, x, targets, schema, convention)
                    ?? throw new System.InvalidOperationException(
                        $"A '@foreign_key' of '{entity.Name}' names what gives no column."
                    )
                )
        );

        return result;
    }

    /// <summary>Builds the physical foreign key definition for a to-one reference (024, 084).</summary>
    public static ForeignKeyDef DefinitionOf(
        EntityModel entity,
        string table,
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns,
        TableRef targetTable
    )
    {
        var deleteRule = entity.CollectionOwner is not null
            ? ForeignKeyDeleteRule.Delete
            : reference.DeleteRule;

        return new ForeignKeyDef(
            NameOf(table, columns),
            new EquatableArray<ForeignKeyColumn>([
                .. columns.Select(x => new ForeignKeyColumn(x.Column, x.Referenced)),
            ]),
            targetTable
        )
        {
            DeleteRule = deleteRule,
            SetNullColumns = SetNullColumnsOf(deleteRule, reference, columns),
        };
    }

    /// <summary>
    /// The reference's own columns for <c>ON DELETE SET NULL (cols)</c> when sharing columns of the owner (084),
    /// or empty when the whole foreign key is nulled or the rule is not <c>null</c>.
    /// </summary>
    public static EquatableArray<string> SetNullColumnsOf(
        ForeignKeyDeleteRule deleteRule,
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns
    ) =>
        deleteRule == ForeignKeyDeleteRule.Null && reference.Shared.Count > 0
            ? new EquatableArray<string>([.. columns.Own().Select(x => x.Column)])
            : default;

    /// <summary>The name of the foreign key of each to-one reference of an entity, with the member.</summary>
    public static IEnumerable<(string Name, string Member)> Named(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var table = EntityTables.NameOf(entity, convention);

        return EntityColumns
            .ToOne(entity)
            .Select(x => (NameOf(table, targets.ColumnsOf(entity, x, convention)), x.Name));
    }

    public static string NameOf(string table, IReadOnlyList<ReferenceColumn> columns) =>
        NameOf(table, columns.Select(x => x.Column));

    /// <summary>The name that a foreign key held by a kept column has on <paramref name="table"/>.</summary>
    public static string NameOf(string table, string? sqlName, HeldSide held) =>
        sqlName ?? NameOf(table, held.Columns.Select(x => x.Column));

    /// <summary>The name that a foreign key over these columns has when none is written.</summary>
    public static string NameOf(string table, IEnumerable<string> columns) =>
        ConstraintNames.Of($"{table}_{string.Join("_", columns)}", "fkey");
}
