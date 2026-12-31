using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.PostgreSql;

/// <summary>
/// Says, before anything is changed, that a server is older than a view needs (099): every one is made with
/// <c>security_invoker</c>, which PostgreSQL has since 15.
/// </summary>
internal static class ViewServerCheck
{
    /// <summary>The number of the diagnostic.</summary>
    public const string Code = "ORM690";

    private const string Needs =
        "A view needs PostgreSQL 15, for 'security_invoker'; this server is ";

    private const string IsTooOld =
        "pg_catalog.current_setting('server_version_num')::integer < 150000";

    // Without what a distribution adds, as in '14.25 (Debian 14.25-1)'.
    private const string Version =
        "pg_catalog.split_part(pg_catalog.current_setting('server_version'), ' ', 1)";

    /// <summary>A statement that fails on such a server with the code and what is wrong, for a script.</summary>
    public static string Guard { get; } =
        PostgreSqlText.Block(
            $"BEGIN IF {IsTooOld} THEN RAISE EXCEPTION '%', "
                + $"{PostgreSqlText.Literal($"{Code}: {Needs}")} || {Version} || '.'; END IF; END"
        );

    /// <summary>What is wrong with the server, or null when it can hold a view.</summary>
    /// <param name="session">A session of PostgreSQL. It is only read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask<string?> ProblemOfAsync(
        IDbSession session,
        CancellationToken cancellationToken
    )
    {
        var olderVersions = session.QueryAsync(
            new AdmittedStatement(new PreparedStatement($"SELECT {Version} WHERE {IsTooOld}")),
            static reader => reader.GetValue<string>(0),
            cancellationToken
        );

        await foreach (var version in olderVersions.ConfigureAwait(false))
        {
            return $"{Needs}{version}.";
        }

        return null;
    }
}
