using Goodb.Migrations.Changes.PostgreSql;
using Goodb.PostgreSql;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Makes of a session one that has run nothing, as each migration is to find it. It is <c>DISCARD ALL</c> without the
/// release of the advisory locks, which would give up the lock of the run. The statements that a driver prepared stay.
/// </summary>
internal static class PostgreSqlSessionReset
{
    public static IReadOnlyList<string> Statements { get; } =
    [
        "SET SESSION AUTHORIZATION DEFAULT",
        // Not among what 'RESET ALL' resets.
        "RESET ROLE",
        "RESET ALL",
        "CLOSE ALL",
        "UNLISTEN *",
        "DISCARD PLANS",
        "DISCARD TEMPORARY",
        "DISCARD SEQUENCES",
        PostgreSqlText.Block(
            "DECLARE kept record; BEGIN "
                + "FOR kept IN SELECT name FROM pg_catalog.pg_prepared_statements WHERE from_sql "
                + "LOOP EXECUTE pg_catalog.format('DEALLOCATE %I', kept.name); END LOOP; END"
        ),
    ];
}
