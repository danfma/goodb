using System.Collections.Generic;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// The clauses of a key, a unique constraint and a foreign key, written the same by every renderer. The names are
/// given already quoted.
/// </summary>
internal static class KeyClauses
{
    public static string PrimaryKey(IEnumerable<string> columns) =>
        "PRIMARY KEY (" + string.Join(", ", columns) + ")";

    public static string Unique(IEnumerable<string> columns) =>
        "UNIQUE (" + string.Join(", ", columns) + ")";

    public static string ForeignKey(
        IEnumerable<string> columns,
        string table,
        IEnumerable<string> referencedColumns
    ) =>
        "FOREIGN KEY ("
        + string.Join(", ", columns)
        + ") REFERENCES "
        + table
        + " ("
        + string.Join(", ", referencedColumns)
        + ")";
}
