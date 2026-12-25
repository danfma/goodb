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

    /// <summary>Whether a constraint is over exactly these columns, in this order.</summary>
    public static string IsOver(IEnumerable<string> columns) =>
        "k.conkey = ARRAY(SELECT a.attnum FROM unnest(ARRAY["
        + string.Join(", ", columns.Select(Literal))
        + "]) WITH ORDINALITY AS c(name, n) JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attname = c.name "
        + "AND NOT a.attisdropped ORDER BY c.n)";

    /// <summary>Whether no foreign key depends on the constraint.</summary>
    public const string IsFree =
        "NOT EXISTS (SELECT 1 FROM pg_constraint f WHERE f.contype = 'f' AND f.conindid = k.conindid)";

    /// <summary><c>EXECUTE</c> of an <c>ALTER TABLE</c> with a constraint whose name is in a variable.</summary>
    public static string Drop(string table, string variable) =>
        $"EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I', {Literal(table)}, {variable});";

    public static string Rename(string table, string variable, string name) =>
        $"EXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', {Literal(table)}, {variable}, {Literal(name)});";
}
