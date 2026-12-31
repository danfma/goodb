using Goodb.PostgreSql;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>
/// The statements that look a constraint up in the catalog: by its name, and a primary key, a <c>unique</c> or a
/// foreign key also by what it is, since a database may hold it under another name (031, "Names from older versions").
/// </summary>
internal static class ConstraintCatalog
{
    /// <summary><c>FROM pg_constraint k WHERE …</c> over the constraints of one kind of a table.</summary>
    public static string Of(string table, char kind) =>
        $"FROM pg_constraint k WHERE k.conrelid = {PostgreSqlText.Literal(table)}::regclass AND k.contype = '{kind}'";

    /// <summary>
    /// Whether a constraint is over exactly these columns, in this order. As many as asked for: one that the table does
    /// not have would otherwise be left out, and a constraint over the others taken. A name is cut as PostgreSQL cuts
    /// it, at 63 bytes.
    /// </summary>
    public static string IsOver(IReadOnlyCollection<string> columns) =>
        $"cardinality(k.conkey) = {columns.Count} AND k.conkey = ARRAY(SELECT a.attnum FROM unnest(ARRAY["
        + string.Join(", ", columns.Select(PostgreSqlText.Literal))
        + "]) WITH ORDINALITY AS c(name, n) JOIN pg_attribute a ON a.attrelid = k.conrelid "
        + "AND a.attname = c.name::name AND NOT a.attisdropped ORDER BY c.n)";

    /// <summary>
    /// Whether a foreign key holds in exactly these columns the columns of its target beside them, in any order: a table
    /// may have another one over the same columns, to others of the target.
    /// </summary>
    public static string Pairs(IReadOnlyCollection<(string Column, string Referenced)> pairs) =>
        $"cardinality(k.conkey) = {pairs.Count} AND {pairs.Count} = (SELECT count(*) FROM unnest("
        + $"{Names(pairs.Select(x => x.Column))}, {Names(pairs.Select(x => x.Referenced))}) AS p(own, referred) "
        + "JOIN pg_attribute o ON o.attrelid = k.conrelid AND o.attname = p.own AND NOT o.attisdropped "
        + "JOIN pg_attribute r ON r.attrelid = k.confrelid AND r.attname = p.referred AND NOT r.attisdropped "
        + "JOIN unnest(k.conkey, k.confkey) AS t(own, referred) ON t.own = o.attnum AND t.referred = r.attnum)";

    private static string Names(IEnumerable<string> names) =>
        $"ARRAY[{string.Join(", ", names.Select(PostgreSqlText.Literal))}]::name[]";

    /// <summary><c>EXECUTE</c> of an <c>ALTER TABLE</c> with a constraint whose name is in a variable.</summary>
    public static string Drop(string table, string variable) =>
        $"EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', {PostgreSqlText.Literal(table)}, {variable});";

    public static string Alter(string table, string variable, string options) =>
        $"EXECUTE format('ALTER TABLE %s ALTER CONSTRAINT %I {options}', {PostgreSqlText.Literal(table)}, {variable});";

    public static string Rename(string table, string variable, string name) =>
        $"EXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', {PostgreSqlText.Literal(table)}, {variable}, {PostgreSqlText.Literal(name)});";
}
