using Goodb.Testing.PostgreSql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Ends the PostgreSQL server of this assembly, once every test has run.</summary>
internal static class PostgresServerTeardown
{
    [After(Assembly)]
    public static Task StopServerAsync() => PostgresServer.StopAsync();
}
