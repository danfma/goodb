using System.Collections.Generic;
using System.Linq;
using System.Text;
using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations;

/// <summary>
/// The constraints a table has in the database, however its snapshot says them. A key of one column is marked on the
/// column or listed with the constraints, and both are the same key; a unique constraint that repeats the key, or
/// another unique constraint, adds none, as PostgreSQL keeps one for the two.
/// </summary>
internal static class DeclaredConstraints
{
    // What PostgreSQL leaves of a table name to make `{table}_pkey` fit the 63 bytes of a name.
    private const int TableBytesInKeyName = 58;

    public static IReadOnlyList<ConstraintSnapshot> Of(TableSnapshot table)
    {
        var keys = table
            .Columns.Where(x => x.PrimaryKey)
            .Select(x => new ConstraintSnapshot(
                ConstraintSnapshotKind.PrimaryKey,
                // PostgreSQL gives such a key the name of a unique constraint over its column, if there is one.
                table.Constraints.FirstOrDefault(c => IsUniqueOver(c, x.Name))?.Name
                    ?? ColumnKeyName(table.Name),
                [x.Name],
                null
            ));

        var declared = keys.Concat(table.Constraints).ToList();

        var covered = new HashSet<string>(
            declared.Where(x => x.Kind == ConstraintSnapshotKind.PrimaryKey).Select(Columns),
            System.StringComparer.Ordinal
        );

        return declared
            .Where(x => x.Kind != ConstraintSnapshotKind.Unique || covered.Add(Columns(x)))
            .ToList();
    }

    private static bool IsUniqueOver(ConstraintSnapshot constraint, string column) =>
        constraint.Kind == ConstraintSnapshotKind.Unique
        && constraint.Columns.Count == 1
        && constraint.Columns[0] == column;

    private static string Columns(ConstraintSnapshot constraint) =>
        string.Join('\0', constraint.Columns);

    // The name PostgreSQL gives the key a column declares.
    private static string ColumnKeyName(string table)
    {
        var bytes = 0;
        var kept = new StringBuilder(table.Length);

        foreach (var rune in table.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;

            if (bytes > TableBytesInKeyName)
            {
                break;
            }

            kept.Append(rune.ToString());
        }

        return kept.Append("_pkey").ToString();
    }
}
