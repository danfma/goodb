using Goodb.Provider.PostgreSql;
using Goodb.Testing.PostgreSql;

namespace Goodb.FunctionalTests.Infra;

/// <summary>
/// The <see cref="TestDatabases"/> of this assembly, over the server that <see cref="PostgresFixture"/> uses and stops.
/// </summary>
public static class Databases
{
    private static readonly Lazy<Task<TestDatabases>> Run = new(StartAsync);

    public static async Task<TestDatabase> CreateAsync()
    {
        var databases = await Run.Value;

        return await databases.CreateAsync();
    }

    public static async Task StopAsync()
    {
        // A start that failed was reported by the tests that asked for a database.
        if (!Run.IsValueCreated || !Run.Value.IsCompletedSuccessfully)
        {
            return;
        }

        var databases = await Run.Value;
        await databases.DisposeAsync();
    }

    private static async Task<TestDatabases> StartAsync() =>
        await TestDatabases.StartAsync(
            await PostgresServer.ConnectionStringAsync(),
            connectionString => GoodbPostgres.EnsureCreatedAsync(connectionString).AsTask()
        );
}
