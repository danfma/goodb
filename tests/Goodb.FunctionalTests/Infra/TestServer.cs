using Goodb.Provider.PostgreSql;
using Goodb.Testing.PostgreSql;

namespace Goodb.FunctionalTests.Infra;

/// <summary>
/// The <see cref="TestDatabases"/> of this assembly, over the server that <see cref="PostgresFixture"/> uses and stops.
/// </summary>
public static class TestServer
{
    private static readonly Lazy<Task<TestDatabases>> Run = new(StartAsync);

    public static async Task<TestDatabase> CreateDatabaseAsync()
    {
        var databases = await Run.Value;

        return await databases.CreateAsync();
    }

    /// <summary>The connection string of the server, as the user that creates the databases.</summary>
    public static async Task<string> ConnectionStringAsync()
    {
        // Not dropped on its own: it goes away with the server.
        var database = await PostgresDatabase.CreateAsync();

        return database.ConnectionString;
    }

    public static async Task StopAsync()
    {
        if (!Run.IsValueCreated)
        {
            return;
        }

        var databases = await Run.Value;
        await databases.DisposeAsync();
    }

    private static async Task<TestDatabases> StartAsync() =>
        await TestDatabases.StartAsync(
            await ConnectionStringAsync(),
            connectionString => GoodbPostgres.EnsureCreatedAsync(connectionString).AsTask()
        );
}
