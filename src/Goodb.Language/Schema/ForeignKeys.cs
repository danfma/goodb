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
    /// One for each to-one reference, in the order of <see cref="EntityColumns.ToOne"/>, named as <c>@foreign_key</c>
    /// says (091), or <c>{table}_{column}_fkey</c> (shortened past 63 bytes). A reference only
    /// reaches the entities of <paramref name="targets"/>; one that reaches none, or one without a key, throws: without
    /// its key the column would have a type that nobody chose.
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

            if (
                !reference.HasExplicitKey
                && targets.KeyOf(target, convention).Problem != KeyProblem.None
            )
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

        return result;
    }

    /// <summary>Builds the physical foreign key definition for a to-one reference (024, 084, 086).</summary>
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
            NameOf(table, reference, columns),
            new EquatableArray<ForeignKeyColumn>([
                .. columns.Select(x => new ForeignKeyColumn(x.Column, x.Referenced)),
            ]),
            targetTable
        )
        {
            DeleteRule = deleteRule,
            CheckTime = reference.CheckTime,
            SetNullColumns = SetNullColumnsOf(deleteRule, columns),
            IsNameWritten = reference.ForeignKeyName is not null,
        };
    }

    /// <summary>
    /// The columns cleared by <c>@when_deleted(null)</c>: the reference's own columns, or, when every part is shared,
    /// the optional shared members among them (084, 086).
    /// </summary>
    public static IReadOnlyList<ReferenceColumn> ClearedColumnsOf(
        IReadOnlyList<ReferenceColumn> columns
    ) => columns.NullableColumns();

    /// <summary>
    /// The subset of foreign key columns for <c>ON DELETE SET NULL (cols)</c> on PostgreSQL 15+ (084, 086), or empty
    /// when every column of the foreign key is cleared (plain <c>ON DELETE SET NULL</c>) or the rule is not <c>null</c>.
    /// </summary>
    public static EquatableArray<string> SetNullColumnsOf(
        ForeignKeyDeleteRule deleteRule,
        IReadOnlyList<ReferenceColumn> columns
    )
    {
        if (deleteRule != ForeignKeyDeleteRule.Null)
        {
            return default;
        }

        var distinctAll = columns
            .Select(x => x.Column)
            .Distinct(System.StringComparer.Ordinal)
            .Count();

        var distinctCleared = ClearedColumnsOf(columns)
            .Select(x => x.Column)
            .Distinct(System.StringComparer.Ordinal)
            .ToList();

        return distinctCleared.Count > 0 && distinctCleared.Count < distinctAll
            ? new EquatableArray<string>([.. distinctCleared])
            : default;
    }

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
            .Select(x => (NameOf(table, x, targets.ColumnsOf(entity, x, convention)), x.Name));
    }

    private static string NameOf(
        string table,
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns
    ) =>
        reference.ForeignKeyName?.Name.Value
        ?? ConstraintNames.Of($"{table}_{string.Join("_", columns.Select(x => x.Column))}", "fkey");
}
