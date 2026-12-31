using System.Globalization;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Asks SQLite what keeps the table of an external entity (049), or an external view (099), from being the one that is
/// declared. It is one query, so that <c>apply</c> and a script ask the same.
/// </summary>
internal static class SqliteExternalQuestion
{
    // A column is filled by a default, by the row id, or by the expression that generates it (hidden 2 and 3).
    private const string IsFilled =
        "(there.dflt_value IS NOT NULL OR there.hidden IN (2, 3) "
        + "OR (there.pk = 1 AND upper(there.type) = 'INTEGER' AND (SELECT count(*) FROM found WHERE pk > 0) = 1))";

    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    /// <summary>
    /// A row for each difference, in order: none when the database has what is declared. The columns are rows of one
    /// <c>VALUES</c>, as SQLite joins 500 queries at most.
    /// </summary>
    public static string Of(PhysicalTable table)
    {
        var name = SqliteRenderer.TableName(table.Table);
        var quoted = Renderer.Quote(name);
        var isView = table.External!.IsView;
        var other = isView ? FoundRelation.Table : FoundRelation.View;
        var columns = table.Columns.Select((x, i) => Declared(x.Definition, quoted, i + 1));

        // A column that a view computes has no declared type, so that only its name is known.
        var difference =
            "CASE WHEN there.name IS NULL THEN '' "
            + (isView ? "WHEN there.type = '' THEN NULL " : string.Empty)
            + $"WHEN {SqliteAffinities.InSql("there.type")} <> declared.affinity "
            + "THEN ' is ' || there.type || ', and the declared type is ' || declared.type "
            + $"WHEN declared.is_filled AND NOT {IsFilled} "
            + "THEN ' has no default, and the declaration says it has one' END";

        return $"WITH declared(place, name, start, type, affinity, is_filled) AS (VALUES {string.Join(", ", columns)}), "
            + $"found AS (SELECT name, type, dflt_value, hidden, pk FROM pragma_table_xinfo({Literal(name)}, 'main')) "
            + "SELECT said FROM ("
            + $"SELECT 0 AS place, {Literal(ExternalDifference.Missing(table, quoted))} AS said WHERE NOT {IsThere(name, "'table', 'view'")} "
            + $"UNION ALL SELECT 0, {Literal(ExternalDifference.OfKind(table, quoted, other)!)} WHERE {IsThere(name, isView ? "'table'" : "'view'")} "
            + $"UNION ALL SELECT declared.place, declared.start || {difference} || {Literal(ExternalDifference.OfColumn(table, string.Empty))} "
            + "FROM declared LEFT JOIN found AS there ON there.name = declared.name COLLATE NOCASE "
            + $"WHERE {IsThere(name, isView ? "'view'" : "'table'")}"
            + ") WHERE said IS NOT NULL ORDER BY place";
    }

    private static string Declared(ColumnDef column, string table, int place)
    {
        var type = Renderer.TypeName(column.DslType);

        var isLeftToTheDatabase =
            column.IsGenerated || Renderer.ColumnDefaultOf(column) is not null;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"({place}, {Literal(column.Name)}, {Literal($"column \"{column.Name}\" of {table}")}, {Literal(type)}, '{SqliteAffinities.Of(type)}', {(isLeftToTheDatabase ? 1 : 0)})"
        );
    }

    private static string IsThere(string name, string types) =>
        $"EXISTS (SELECT 1 FROM main.sqlite_schema WHERE type IN ({types}) AND name = {Literal(name)} COLLATE NOCASE)";

    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
