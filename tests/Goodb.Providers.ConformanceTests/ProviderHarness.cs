using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Testcontainers.PostgreSql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A provider under test, set up from one authored source (FR-007): PostgreSQL runs against an ephemeral
/// Testcontainers database; SQLite runs against a fresh shared in-memory store (no Docker). Either way the
/// schema is applied and an <see cref="ISessionFactory"/> with the generated units is returned. Each
/// instance is an isolated store; dispose tears it down.
/// </summary>
internal sealed class ProviderHarness : IAsyncDisposable
{
    private readonly PostgreSqlContainer? _container;

    private ProviderHarness(
        ISessionFactory factory,
        string connectionString,
        PostgreSqlContainer? container
    )
    {
        Factory = factory;
        ConnectionString = connectionString;
        _container = container;
    }

    public ISessionFactory Factory { get; }

    /// <summary>For what another tool would do with the same database.</summary>
    public string ConnectionString { get; }

    public static async Task<ProviderHarness> CreateAsync(string provider)
    {
        switch (provider)
        {
            case "postgres":
                return await StartPostgresAsync(async connectionString =>
                    await GoodbPostgres.EnsureCreatedAsync(connectionString)
                );

            case "sqlite":
            {
                // A unique shared in-memory database; the factory's data source keeps it alive while the
                // schema is applied (via a sibling connection on the shared cache) and the sessions run.
                var connectionString =
                    $"Data Source=conf_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
                var factory = GoodbSqlite.CreateSessionFactory(connectionString);
                await GoodbSqlite.EnsureCreatedAsync(connectionString);
                return new ProviderHarness(factory, connectionString, container: null);
            }

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(provider),
                    provider,
                    "Unknown provider."
                );
        }
    }

    /// <summary>A PostgreSQL store whose schema <paramref name="createSchema"/> creates.</summary>
    internal static async Task<ProviderHarness> StartPostgresAsync(Func<string, Task> createSchema)
    {
        var container = new PostgreSqlBuilder("postgres:16-alpine").Build();

        try
        {
            await container.StartAsync();
            var connectionString = container.GetConnectionString();
            await createSchema(connectionString);

            return new ProviderHarness(
                GoodbPostgres.CreateSessionFactory(connectionString),
                connectionString,
                container
            );
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
