using Goodb.Testing.PostgreSql;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The roles that <c>schema/outbox.goql</c> and <c>schema/purge.goql</c> write policies for (065, 069). Goodb creates none, and a role is of the whole
/// server, so every server of the assembly has them.
/// </summary>
public static class RolePolicyRoles
{
    public const string Sql = """
        CREATE ROLE outbox_dispatcher NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE outbox_relay NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE outbox_auditor NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE outbox_relay_auditor NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE purge_select NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE purge_insert NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE purge_update NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE purge_delete NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE purge_janitor NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE purge_auditor NOLOGIN NOSUPERUSER NOBYPASSRLS;
        """;

    [Before(HookType.TestDiscovery)]
    public static void Prepare() => PostgresServer.PrepareDatabasesWith(Sql);
}
