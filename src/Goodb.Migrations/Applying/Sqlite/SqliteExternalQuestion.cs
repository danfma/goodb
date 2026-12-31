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
    /// <c>VALUES</c>, as SQLite joins 500 queries at most, with one for each way in which a column is held: it differs when it is
    /// none of them, and the first one says how.
    /// </summary>
    public static string Of(AskedExternal external)
    {
        var table = external.Table;
        var name = SqliteRenderer.TableName(table.Table);
        var quoted = Renderer.Quote(name);
        var isView = table.External!.IsView;
        var other = isView ? FoundRelation.Table : FoundRelation.View;
        var isEither = external.IsOfEitherKind;

        var kinds =
            isEither ? "'table', 'view'"
            : isView ? "'view'"
            : "'table'";

        var columns = external
            .Columns.SelectMany(
                (held, i) => held.Select((x, way) => Declared(x, quoted, i + 1, way))
            )
            .ToList();

        // A declaration may have no column that the last one has too.
        var declared =
            columns.Count == 0
                ? "SELECT 0, 0, '', '', '', '', 0 WHERE 0"
                : $"VALUES {string.Join(", ", columns)}";

        var isUnderNoOtherName = external.LaterName is { } later
            ? $" AND NOT {IsThere(SqliteRenderer.TableName(later), "'table', 'view'")}"
            : string.Empty;

        // A column that a view computes has no declared type, so that only its name is known.
        var difference =
            "CASE WHEN there.name IS NULL THEN '' "
            + (
                isView || isEither
                    ? $"WHEN there.type = '' AND {IsThere(name, "'view'")} THEN NULL "
                    : string.Empty
            )
            + $"WHEN {SqliteAffinities.InSql("there.type")} <> declared.affinity "
            + "THEN ' is ' || there.type || ', and the declared type is ' || declared.type "
            + $"WHEN declared.is_filled AND NOT {IsFilled} "
            + "THEN ' has no default, and the declaration says it has one' END";

        return $"WITH declared(place, way, name, start, type, affinity, is_filled) AS ({declared}), "
            + $"found AS (SELECT name, type, dflt_value, hidden, pk FROM pragma_table_xinfo({Literal(name)}, 'main')) "
            + "SELECT said FROM (SELECT place, min(way), said FROM ("
            + $"SELECT 0 AS place, 0 AS way, {Literal(ExternalDifference.Missing(table, quoted))} AS said WHERE NOT {IsThere(name, "'table', 'view'")}{isUnderNoOtherName} "
            + $"UNION ALL SELECT 0, 0, {Literal(ExternalDifference.OfKind(table, quoted, other)!)} "
            + $"WHERE {IsThere(name, "'table', 'view'")} AND NOT {IsThere(name, kinds)} "
            + $"UNION ALL SELECT declared.place, declared.way, declared.start || {difference} || {Literal(ExternalDifference.OfColumn(table, string.Empty))} "
            + "FROM declared LEFT JOIN found AS there ON there.name = declared.name COLLATE NOCASE "
            + $"WHERE {IsThere(name, kinds)}"
            + ") GROUP BY place HAVING count(said) = count(*)) ORDER BY place";
    }

    private static string Declared(ColumnDef column, string table, int place, int way)
    {
        var type = Renderer.TypeName(column.DslType);

        var isLeftToTheDatabase =
            column.IsGenerated || Renderer.ColumnDefaultOf(column) is not null;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"({place}, {way}, {Literal(column.Name)}, {Literal($"column \"{column.Name}\" of {table}")}, {Literal(type)}, '{SqliteAffinities.Of(type)}', {(isLeftToTheDatabase ? 1 : 0)})"
        );
    }

    private static string IsThere(string name, string types) =>
        $"EXISTS (SELECT 1 FROM main.sqlite_schema WHERE type IN ({types}) AND name = {Literal(name)} COLLATE NOCASE)";

    private static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
