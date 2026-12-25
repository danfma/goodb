using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations;

/// <summary>
/// The constraints a table has in the database, however its snapshot says them. A key of one column is marked on the
/// column or listed with the constraints, and both are the same key; a unique constraint that repeats the key, or
/// another unique constraint, adds none, as PostgreSQL keeps one for the two.
/// </summary>
internal static class DeclaredConstraints
{
    public static IReadOnlyList<ConstraintSnapshot> Of(TableSnapshot table)
    {
        var keys = table
            .Columns.Where(x => x.PrimaryKey)
            .Select(x => new ConstraintSnapshot(
                ConstraintSnapshotKind.PrimaryKey,
                ConstraintNames.OfColumnKey(table.Name),
                [x.Name],
                null
            ));

        var declared = keys.Concat(table.Constraints).ToList();

        var covered = new HashSet<string>(
            declared.Where(x => x.Kind == ConstraintSnapshotKind.PrimaryKey).Select(Columns),
            System.StringComparer.Ordinal
        );

        var kept = new List<ConstraintSnapshot>(declared.Count);

        foreach (var constraint in declared)
        {
            var repeats =
                constraint.Kind == ConstraintSnapshotKind.Unique
                && !covered.Add(Columns(constraint));

            if (!repeats)
            {
                kept.Add(constraint);
            }
        }

        return kept;
    }

    /// <summary>The unique constraints the snapshot lists that <see cref="Of"/> leaves out.</summary>
    public static IReadOnlyList<ConstraintSnapshot> Repeated(TableSnapshot table)
    {
        var declared = Of(table);

        return table.Constraints.Where(x => !declared.Contains(x)).ToList();
    }

    public static string Columns(ConstraintSnapshot constraint) =>
        string.Join('\0', constraint.Columns);
}
