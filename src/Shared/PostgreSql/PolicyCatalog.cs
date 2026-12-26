namespace Goodb.PostgreSql;

/// <summary>What the catalogue of PostgreSQL says of a policy that Goodb wrote (041).</summary>
internal static class PolicyCatalog
{
    /// <summary>
    /// Whether a row <c>p</c> of <c>pg_policy</c> is the policy of a schema: permissive, for every command, and with the
    /// comment that Goodb writes, which holds the condition. The roles it governs are another question.
    /// </summary>
    /// <param name="comment">The parameter that holds the comment, such as <c>$3</c>.</param>
    public static string IsWritten(string comment) =>
        "p.polpermissive AND p.polcmd = '*' "
        + $"AND pg_catalog.obj_description(p.oid, 'pg_policy') = {comment}";
}
