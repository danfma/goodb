using Goodb.Testing.PostgreSql;
using TUnit.Core;

namespace Goodb.PostgreSqlAlone.Tests;

/// <summary>Stops the server once every test of the assembly has run.</summary>
public static class PostgresTeardown
{
    [After(Assembly)]
    public static async Task StopAsync() => await PostgresServer.StopAsync();
}
