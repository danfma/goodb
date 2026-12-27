using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The constraints a table is created with, out of those its entity declares, so that each of them is one the database
/// keeps.
/// </summary>
internal static class TableConstraints
{
    /// <summary>
    /// A unique constraint over the columns of the key adds nothing: PostgreSQL keeps one constraint for both. Its name,
    /// when one was written with <c>name:</c>, is the name of a key that a column declares, as PostgreSQL has it.
    /// </summary>
    public static CreateTableStatement Declare(CreateTableStatement table)
    {
        var columns = table.Columns.ToList();
        var constraints = (table.TableConstraints ?? []).ToList();
        var columnKey = columns.FirstOrDefault(x => x.PrimaryKey);

        var keyName = columnKey is null
            ? null
            : constraints.FirstOrDefault(x => x.IsNameWritten && IsUniqueOver(x, [columnKey.Name]));

        if (keyName is not null)
        {
            columns[columns.IndexOf(columnKey!)] = columnKey! with { PrimaryKey = false };

            constraints.Insert(0, keyName with { Kind = ConstraintIrKind.PrimaryKey });
        }

        var key =
            constraints.FirstOrDefault(x => x.Kind == ConstraintIrKind.PrimaryKey)?.Columns
            ?? (columnKey is null ? null : [columnKey.Name]);

        var kept = key is null
            ? constraints
            : constraints.Where(x => !IsUniqueOver(x, key)).ToList();

        return table with
        {
            Columns = columns,
            TableConstraints = kept.Count > 0 ? Distinct(kept) : null,
        };
    }

    // What the generator names alike and says the same is one constraint. Two that say something else keep their one
    // name, which RelationNameRules reports: a number would depend on the order of the declarations, and a new
    // constraint before them would change what the names in the database mean.
    private static List<ConstraintDef> Distinct(IReadOnlyList<ConstraintDef> constraints) =>
        constraints
            .Where((x, i) => x.IsNameWritten || !constraints.Take(i).Any(y => IsSame(y, x)))
            .ToList();

    private static bool IsSame(ConstraintDef first, ConstraintDef second) =>
        !first.IsNameWritten
        && SqliteNameComparer.Instance.Equals(first.Name, second.Name)
        && first.Kind == second.Kind
        && first.Database == second.Database
        && ConditionOf(first) == ConditionOf(second)
        && first.Columns.SequenceEqual(second.Columns);

    // Two conditions are the same when PostgreSQL has one text for them.
    private static string? ConditionOf(ConstraintDef constraint) =>
        constraint.Condition is null
            ? null
            : PostgreSqlRenderer.Instance.CheckCondition(constraint);

    private static bool IsUniqueOver(ConstraintDef constraint, IReadOnlyList<string> columns) =>
        constraint.Kind == ConstraintIrKind.Unique && constraint.Columns.SequenceEqual(columns);
}
