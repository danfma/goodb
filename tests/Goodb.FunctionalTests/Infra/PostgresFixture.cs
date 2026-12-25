using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Goodb.FunctionalTests.Infra;

/// <summary>
/// One ephemeral PostgreSQL database, shared across the whole assembly, for the functional-test
/// suite. The first caller starts a <c>postgres:16-alpine</c> container via Testcontainers, applies
/// <em>both</em> GoodbQL modules' schemas (<c>todo</c> + <c>scheduling</c> — each its own DB schema)
/// via <see cref="GoodbPostgres.EnsureCreatedAsync"/>, and exposes the generated
/// <see cref="ISessionFactory"/>. Subsequent callers reuse it. PostgreSQL-only (Docker required),
/// mirroring <c>tests/Goodb.Providers.ConformanceTests/ProviderHarness.cs</c>.
///
/// The container is disposed once the assembly has run, so none is left where the Testcontainers
/// resource reaper does not run.
/// </summary>
public static class PostgresFixture
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static ISessionFactory? _factory;
    private static PostgreSqlContainer? _container;

    /// <summary>Lazily starts the shared container (once) and returns the generated session factory.</summary>
    public static async Task<ISessionFactory> FactoryAsync()
    {
        if (_factory is not null)
        {
            return _factory;
        }

        await Gate.WaitAsync();
        try
        {
            if (_factory is null)
            {
                // Kept before it starts, so that a schema that cannot be created leaves nothing running either.
                _container = new PostgreSqlBuilder("postgres:16-alpine").Build();
                await _container.StartAsync();
                var connectionString = _container.GetConnectionString();
                await GoodbPostgres.EnsureCreatedAsync(connectionString);
                _factory = GoodbPostgres.CreateSessionFactory(connectionString);
            }
        }
        finally
        {
            Gate.Release();
        }

        return _factory;
    }

    /// <summary>Disposes the factory and its container, once every test has run.</summary>
    [After(Assembly)]
    public static async Task StopAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>Opens a session against the shared database.</summary>
    public static async Task<ISession> OpenSessionAsync()
    {
        var factory = await FactoryAsync();
        return await factory.OpenSessionAsync();
    }

    /// <summary>
    /// Runs <paramref name="action"/> and returns the <see cref="PostgresException"/> the live database
    /// raised, or <c>null</c> if it completed. Only a <see cref="PostgresException"/> is captured — any
    /// other exception (wrong column, missing FK row, dead transaction, serialization fault) is NOT a
    /// constraint rejection and propagates, so a test fails loudly rather than passing for the wrong
    /// reason. Callers assert the expected <c>SqlState</c> (e.g. <c>23505</c> unique, <c>23514</c>
    /// check) so the *intended* constraint is proven enforced (spec SC-006), not merely some DB error.
    /// </summary>
    public static async Task<PostgresException?> Capture(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (PostgresException ex)
        {
            return ex;
        }
    }

    private static int _daySeed = 1000;

    /// <summary>
    /// A process-unique <c>day</c> value for the scheduling domain's global <c>unique (day, slot)</c>
    /// constraint. Each call returns a distinct day, so tests never collide on the shared database
    /// under parallel execution — no hand-picked day ranges to keep disjoint.
    /// </summary>
    public static int NextDay() => Interlocked.Increment(ref _daySeed);
}
