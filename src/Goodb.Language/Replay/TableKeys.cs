using System.Collections.Generic;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>What a table is told apart by on each database: two tables with one of these are one table there.</summary>
internal static class TableKeys
{
    public static IEnumerable<string> Of(TableRef table)
    {
        // SQLite, which has no schemas, ignores the case of ASCII letters.
        var onSqlite = SqliteRenderer.TableName(table).ToCharArray();

        for (var i = 0; i < onSqlite.Length; i++)
        {
            if (onSqlite[i] is >= 'A' and <= 'Z')
            {
                onSqlite[i] = (char)(onSqlite[i] + ('a' - 'A'));
            }
        }

        yield return "sqlite\0" + new string(onSqlite);
        yield return "postgres\0"
            + ConstraintNames.AsStored(table.Schema!)
            + "\0"
            + ConstraintNames.AsStored(table.Name);
    }
}
