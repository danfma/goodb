namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>
/// The statements that look a constraint up in the catalog: by its name, and a primary key, a <c>unique</c> or a
/// foreign key also by what it is, since a database may hold it under another name (031, "Names from older versions").
/// </summary>
internal static class CatalogLookups
{
    /// <summary>A block of PL/pgSQL, between dollar quotes that nothing in it closes.</summary>
    public static string Block(string body)
    {
        var tag = "$goodb$";

        for (var i = 1; body.Contains(tag, StringComparison.Ordinal); i++)
        {
            tag = $"$goodb{i}$";
        }

        return $"DO {tag} {body} {tag}";
    }

    public static string Literal(string text) => "'" + text.Replace("'", "''") + "'";

    /// <summary><c>FROM pg_constraint k WHERE …</c> over the constraints of one kind of a table.</summary>
    public static string Of(string table, char kind) =>
        $"FROM pg_constraint k WHERE k.conrelid = {Literal(table)}::regclass AND k.contype = '{kind}'";

    /// <summary>
    /// Whether a constraint is over exactly these columns, in this order. As many as asked for: one that the table does
    /// not have would otherwise be left out, and a constraint over the others taken. A name is cut as PostgreSQL cuts
    /// it, at 63 bytes.
    /// </summary>
    public static string IsOver(IReadOnlyCollection<string> columns) =>
        $"cardinality(k.conkey) = {columns.Count} AND k.conkey = ARRAY(SELECT a.attnum FROM unnest(ARRAY["
        + string.Join(", ", columns.Select(Literal))
        + "]) WITH ORDINALITY AS c(name, n) JOIN pg_attribute a ON a.attrelid = k.conrelid "
        + "AND a.attname = c.name::name AND NOT a.attisdropped ORDER BY c.n)";

    /// <summary><c>EXECUTE</c> of an <c>ALTER TABLE</c> with a constraint whose name is in a variable.</summary>
    public static string Drop(string table, string variable) =>
        $"EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', {Literal(table)}, {variable});";

    public static string Rename(string table, string variable, string name) =>
        $"EXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', {Literal(table)}, {variable}, {Literal(name)});";
}
