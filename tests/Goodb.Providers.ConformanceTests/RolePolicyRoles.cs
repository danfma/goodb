using Goodb.Testing.PostgreSql;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The roles that <c>schema/outbox.goql</c> writes policies for (065). Goodb creates none, and a role is of the whole
/// server, so every server of the assembly has them.
/// </summary>
public static class RolePolicyRoles
{
    public const string Sql = """
        CREATE ROLE outbox_dispatcher NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE outbox_relay NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE outbox_auditor NOLOGIN NOSUPERUSER NOBYPASSRLS;
        CREATE ROLE outbox_relay_auditor NOLOGIN NOSUPERUSER NOBYPASSRLS;
        """;

    [Before(HookType.TestDiscovery)]
    public static void Prepare() => PostgresServer.PrepareDatabasesWith(Sql);
}
