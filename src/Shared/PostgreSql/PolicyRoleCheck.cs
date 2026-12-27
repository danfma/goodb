using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.PostgreSql;

/// <summary>
/// Says, before anything is changed, that a role which a policy names (065) is not in the database. Goodb creates no
/// role and grants nothing.
/// </summary>
internal static class PolicyRoleCheck
{
    /// <summary>The number of the diagnostic.</summary>
    public const string Code = "ORM523";

    private static readonly string Missing =
        $"SELECT d.name FROM pg_catalog.unnest({TextList.Items("$1")}) AS d(name) "
        + "WHERE NOT EXISTS (SELECT 1 FROM pg_catalog.pg_roles r WHERE r.rolname = d.name::name)";

    /// <summary>What is wrong with the roles, or null when the database has every one.</summary>
    /// <param name="session">A session of PostgreSQL. It is only read.</param>
    /// <param name="roles">The roles that policies name.</param>
    /// <param name="again">What to do once it is settled, such as <c>run apply again</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask<string?> ProblemOfAsync(
        IDbSession session,
        IEnumerable<string> roles,
        string again,
        CancellationToken cancellationToken
    )
    {
        var named = TextList.Of(roles.Distinct(StringComparer.Ordinal));

        if (named.Length == 0)
        {
            return null;
        }

        var missing = new List<string>();

        var rows = session.QueryAsync(
            new AdmittedStatement(new PreparedStatement(Missing, writer => writer.Write(1, named))),
            static reader => reader.GetValue<string>(0),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            missing.Add(PostgreSqlText.Identifier(row));
        }

        return missing.Count == 0
            ? null
            : $"The database has no role {string.Join(", ", missing)}, which a policy names with 'to:'. Goodb creates "
                + $"no role: create it, as with 'CREATE ROLE {missing[0]} NOLOGIN', and {again}.";
    }
}
