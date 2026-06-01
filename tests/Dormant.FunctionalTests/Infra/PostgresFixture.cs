using Dormant.Abstractions.Sessions;
using Dormant.Provider.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Dormant.FunctionalTests.Infra;

/// <summary>
/// One ephemeral PostgreSQL database, shared across the whole assembly, for the functional-test
/// suite. The first caller starts a <c>postgres:16-alpine</c> container via Testcontainers, applies
/// <em>both</em> DormantQL modules' schemas (<c>todo</c> + <c>scheduling</c> — each its own DB schema)
/// via <see cref="DormantPostgres.EnsureCreatedAsync"/>, and exposes the generated
/// <see cref="ISessionFactory"/>. Subsequent callers reuse it. PostgreSQL-only (Docker required),
/// mirroring <c>tests/Dormant.Providers.ConformanceTests/ProviderHarness.cs</c>.
///
/// The container is cleaned up by the Testcontainers resource reaper (Ryuk) when the test process
/// exits, so no explicit teardown hook is needed.
/// </summary>
public static class PostgresFixture
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static ISessionFactory? _factory;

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
                var container = new PostgreSqlBuilder().WithImage("postgres:16-alpine").Build();
                await container.StartAsync();
                var connectionString = container.GetConnectionString();
                await DormantPostgres.EnsureCreatedAsync(connectionString);
                _factory = DormantPostgres.CreateSessionFactory(connectionString);
            }
        }
        finally
        {
            Gate.Release();
        }

        return _factory;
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
