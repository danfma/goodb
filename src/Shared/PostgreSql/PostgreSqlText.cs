namespace Goodb.PostgreSql;

/// <summary>
/// Text that goes into a statement of PostgreSQL: an identifier, a literal, and a block of PL/pgSQL.
/// </summary>
internal static class PostgreSqlText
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

    public static string Identifier(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    public static string Literal(string text) => "'" + text.Replace("'", "''") + "'";
}
