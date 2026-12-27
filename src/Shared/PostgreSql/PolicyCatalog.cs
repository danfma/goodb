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

    /// <summary>
    /// Whether a row <c>p</c> of <c>pg_policy</c> governs exactly the roles of a list (065), and not <c>PUBLIC</c>.
    /// </summary>
    /// <param name="roles">An expression with the names, as <see cref="TextList.OfInner"/> gives them.</param>
    public static string IsFor(string roles) =>
        $"cardinality(p.polroles) = cardinality({TextList.InnerItems(roles)}) "
        + "AND NOT EXISTS (SELECT 1 FROM unnest(p.polroles) AS o "
        + $"WHERE o = 0 OR pg_catalog.pg_get_userbyid(o)::text <> ALL ({TextList.InnerItems(roles)}))";
}
