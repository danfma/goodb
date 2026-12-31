using System.Collections.Generic;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What a table is told apart by on each database: two tables with one of these are one table there.</summary>
internal static class TableKeys
{
    public static IEnumerable<string> Of(TableRef table, TargetDatabase database)
    {
        if (!database.IsPostgreSqlAlone())
        {
            yield return "sqlite\0" + SqliteNameComparer.Fold(SqliteRenderer.TableName(table));
        }

        if (!database.IsSqliteAlone())
        {
            var (schema, name) = OnPostgreSql(table);

            yield return "postgres\0" + schema + "\0" + name;
        }
    }

    /// <summary>On PostgreSQL, a table is its schema and its name, as far as PostgreSQL keeps them.</summary>
    public static (string Schema, string Name) OnPostgreSql(TableRef table) =>
        (ConstraintNames.AsStored(table.Schema!), ConstraintNames.AsStored(table.Name));
}
