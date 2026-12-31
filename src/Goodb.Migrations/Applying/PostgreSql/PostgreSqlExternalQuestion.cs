using System.Globalization;
using Goodb.Migrations.Translation;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Asks PostgreSQL what keeps the table of an external entity (049), or an external view (099), from being the one that is
/// declared. It is one query, so that <c>apply</c> and a script ask the same.
/// </summary>
internal static class PostgreSqlExternalQuestion
{
    // A foreign table may be what an external entity maps, and a materialized view what an external view does.
    private const string Views = "('v', 'm')";

    private const string Relations = "('r', 'p', 'f', 'v', 'm')";

    // The type of a domain is the one under it, of the column as of what is declared.
    private const string ColumnThere =
        "SELECT pg_catalog.format_type(coalesce(nullif(t.typbasetype, 0), a.atttypid), NULL) AS actual, "
        + "CASE WHEN t.typbasetype <> 0 THEN t.typtypmod ELSE a.atttypmod END AS size, "
        + "pg_catalog.format_type(coalesce(nullif(t.typbasetype, 0), a.atttypid), "
        + "CASE WHEN t.typbasetype <> 0 THEN t.typtypmod ELSE a.atttypmod END) AS sized, "
        + "(a.atthasdef OR a.attidentity <> '' OR t.typdefault IS NOT NULL) AS is_filled "
        + "FROM pg_catalog.pg_attribute a JOIN pg_catalog.pg_type t ON t.oid = a.atttypid "
        + "WHERE a.attrelid = found.relation AND a.attnum > 0 AND NOT a.attisdropped AND a.attname = ";

    private const string ScaleThere = "((((there.size - 4) & 2047) # 1024) - 1024)";

    /// <summary>A row for each difference, in order: none when the database has what is declared.</summary>
    public static string Of(AskedExternal external) =>
        $"SELECT said FROM ({PlacedOf(external)}) AS placed ORDER BY place";

    // With the place of each: nothing of the table or view goes before its columns. A column has a row for each way in which
    // it is held, and differs when it is none of them; the first one says how.
    private static string PlacedOf(AskedExternal external)
    {
        var table = external.Table;
        var name = NameOf(table);
        var isView = table.External!.IsView;
        var other = isView ? FoundRelation.Table : FoundRelation.View;

        var kind =
            external.IsOfEitherKind ? "true"
            : isView ? "found.is_view"
            : "NOT found.is_view";

        IEnumerable<string> parts =
        [
            $"SELECT 0, 0, {Literal(ExternalDifference.Missing(table, name))} WHERE NOT EXISTS (SELECT 1 FROM found)"
                + (
                    external.LaterName is { } later
                        ? $" AND NOT EXISTS ({RelationOf(later)})"
                        : string.Empty
                ),
            $"SELECT 0, 0, {Literal(ExternalDifference.OfKind(table, name, other)!)} FROM found "
                + $"WHERE NOT ({kind})",
            .. external.Columns.SelectMany(
                (held, i) => held.Select((x, way) => OfColumn(table, x, i + 1, way, kind))
            ),
        ];

        return $"WITH found AS ({RelationOf(table.Table)}) "
            + "SELECT place, (array_agg(said ORDER BY way))[1] AS said "
            + $"FROM ({string.Join(" UNION ALL ", parts)}) AS every(place, way, said) "
            + "GROUP BY place HAVING count(said) = count(*)";
    }

    private static string RelationOf(TableRef name) =>
        $"SELECT c.oid AS relation, c.relkind IN {Views} AS is_view FROM pg_catalog.pg_class c "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + $"WHERE n.nspname = coalesce(nullif({Literal(name.Schema ?? string.Empty)}, '')::name, current_schema()) "
        + $"AND c.relname = {Literal(name.Name)}::name AND c.relkind IN {Relations}";

    /// <summary>The block that fails with every difference, before anything of a migration of a script stays.</summary>
    public static string Refusal(
        PreparedMigration migration,
        IReadOnlyList<AskedExternal> externals
    )
    {
        var head =
            $"{DiagnosticDescriptors.ExternalTableDiffers.Id}: {migration.File.Label} was not applied: "
            + $"the {ExternalTableCheck.Lacking(externals)}";

        var asked = string.Join(
            " UNION ALL ",
            externals.Select(
                (x, i) =>
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"SELECT {i}, one.place, one.said FROM ({PlacedOf(x)}) AS one"
                    )
            )
        );

        return PostgreSqlText.Block(
            "DECLARE lacking text; BEGIN "
                + $"SELECT string_agg(said, chr(10) || '  ' ORDER BY external, place) INTO lacking "
                + $"FROM (SELECT min(external) AS external, min(place) AS place, said FROM ({asked}) AS every(external, place, said) GROUP BY said) AS asked; "
                + $"IF lacking IS NOT NULL THEN RAISE EXCEPTION USING MESSAGE = {Literal(head)} || lacking; END IF; END"
        );
    }

    private static string OfColumn(
        PhysicalTable table,
        ColumnDef column,
        int place,
        int way,
        string kind
    )
    {
        // That of '@postgres::column_type' (044), or that of the values of the member.
        var type = Literal(PostgreSqlRenderer.Instance.ColumnTypeName(column));

        var declared =
            "coalesce((SELECT pg_catalog.format_type(coalesce(nullif(d.typbasetype, 0), d.oid), NULL) "
            + $"FROM pg_catalog.pg_type d WHERE d.oid = pg_catalog.to_regtype({type})), {type})";

        var isLeftToTheDatabase =
            column.IsGenerated || PostgreSqlRenderer.Instance.ColumnDefaultOf(column) is not null;

        var start = $"column \"{column.Name}\" of {NameOf(table)}";

        var difference =
            "CASE WHEN there.actual IS NULL THEN '' "
            + $"WHEN NOT ({HoldsTypeOf(column.ColumnType)}) "
            + "THEN ' is ' || there.actual || ', and the declared type is ' || declared.type "
            + $"WHEN NOT ({HoldsSizeOf(column.ColumnType)}) "
            + $"THEN ' is ' || there.sized || {Literal($", which does not hold every value of {column.ColumnType}, the declared type")} "
            + (
                isLeftToTheDatabase
                    ? "WHEN NOT there.is_filled THEN ' has no default, and the declaration says it has one' "
                    : string.Empty
            )
            + "END";

        // Its place is a number of ours, and what is null is no difference.
        return string.Create(
                CultureInfo.InvariantCulture,
                $"SELECT {place}, {way}, {Literal(start)} || {difference} || {Literal(ExternalDifference.OfColumn(table, string.Empty))} "
            )
            + $"FROM found CROSS JOIN (SELECT {declared} AS type) AS declared "
            + $"LEFT JOIN LATERAL ({ColumnThere}{Literal(column.Name)}::name) AS there ON true "
            + $"WHERE {kind}";
    }

    // A member that names no column type takes 'character varying' for 'text'; one that names it, that type alone.
    // A 'String(n)' is held by a 'text' too, which is larger than it (079).
    private static string HoldsTypeOf(DatabaseColumnType? declared) =>
        declared switch
        {
            null => "replace(there.actual, 'character varying', 'text') = declared.type",
            { IsOfSize: true, Characters: not null } =>
                "there.actual IN ('text', 'character varying')",
            _ => "there.actual = declared.type",
        };

    // Whether the column holds what the declared size promises (079). One of no size holds it, as a larger one does. The
    // catalog has the characters, or the precision above 16 bits and the scale in 11, four more than they are.
    private static string HoldsSizeOf(DatabaseColumnType? declared) =>
        declared switch
        {
            { Characters: { } characters } => string.Create(
                CultureInfo.InvariantCulture,
                $"there.size < 0 OR there.size - 4 >= {characters}"
            ),
            { Digits: { } digits } => string.Create(
                CultureInfo.InvariantCulture,
                $"there.size < 0 OR ({ScaleThere} >= {digits.Scale} "
                    + $"AND ((there.size - 4) >> 16) - {ScaleThere} >= {digits.Precision - digits.Scale})"
            ),
            _ => "true",
        };

    private static string NameOf(PhysicalTable table) =>
        $"\"{table.Table.Schema}\".\"{table.Table.Name}\"";

    private static string Literal(string text) => PostgreSqlText.Literal(text);
}
