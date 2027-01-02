using Goodb.Abstractions.Querying;

namespace Goodb.PostgreSql;

/// <summary>What the catalogue of PostgreSQL says of a policy that Goodb wrote (041).</summary>
internal static class PolicyCatalog
{
    /// <summary>The command of a policy for every command, as an expression of SQL.</summary>
    public const string EveryCommand = "'*'";

    /// <summary>The comment of a row <c>p</c> of <c>pg_policy</c>, as an expression of SQL.</summary>
    public const string Comment = "pg_catalog.obj_description(p.oid, 'pg_policy')";

    /// <summary>
    /// Whether a row <c>p</c> of <c>pg_policy</c> is the policy of a schema: permissive, for its command, and with the
    /// comment that Goodb writes, which holds the condition. The roles it governs are another question.
    /// </summary>
    /// <param name="comment">The parameter that holds the comment, such as <c>$3</c>.</param>
    /// <param name="command">An expression with what <c>polcmd</c> holds, as <see cref="CommandOf"/> gives it.</param>
    public static string IsWritten(string comment, string command) =>
        $"{IsShaped(command)} AND {Comment} = {comment}";

    /// <summary>The same without the comment, by which alone the condition is known.</summary>
    /// <param name="command">An expression with what <c>polcmd</c> holds, as <see cref="CommandOf"/> gives it.</param>
    public static string IsShaped(string command) =>
        $"p.polpermissive AND p.polcmd::text = {command}";

    /// <summary>How <c>pg_policy.polcmd</c> writes the command of a policy (069).</summary>
    /// <param name="commands">One command, or all of them.</param>
    public static string CommandOf(PolicyCommands commands) =>
        commands switch
        {
            PolicyCommands.Select => "r",
            PolicyCommands.Insert => "a",
            PolicyCommands.Update => "w",
            PolicyCommands.Delete => "d",
            PolicyCommands.All => "*",
            _ => throw new ArgumentOutOfRangeException(
                nameof(commands),
                commands,
                "A policy is for one command or for all."
            ),
        };

    /// <summary>
    /// Whether a row <c>p</c> of <c>pg_policy</c> governs exactly the roles of a list (065), and not <c>PUBLIC</c>.
    /// </summary>
    /// <param name="roles">An expression with the names, as <see cref="TextList.OfInner"/> gives them.</param>
    public static string IsFor(string roles) =>
        $"cardinality(p.polroles) = cardinality({TextList.InnerItems(roles)}) "
        + "AND NOT EXISTS (SELECT 1 FROM unnest(p.polroles) AS o "
        + $"WHERE o = 0 OR pg_catalog.pg_get_userbyid(o)::text <> ALL ({TextList.InnerItems(roles)}))";
}
