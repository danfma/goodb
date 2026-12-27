using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Testing.PostgreSql;
using Npgsql;

namespace Goodb.FunctionalTests.Infra;

/// <summary>
/// One PostgreSQL database, shared across the whole assembly, for the functional-test suite. The first caller
/// creates it in the <see cref="PostgresServer"/>, applies the schemas of the GoodbQL modules (<c>todo</c>,
/// <c>scheduling</c> and <c>notebook</c> — each its own DB schema) via <see cref="GoodbPostgres.EnsureCreatedAsync"/>, and exposes the
/// generated <see cref="ISessionFactory"/>. Subsequent callers reuse it. PostgreSQL-only (Docker required).
///
/// The server is disposed once the assembly has run, so no container is left where the Testcontainers resource
/// reaper does not run.
/// </summary>
public static class PostgresFixture
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static ISessionFactory? _factory;

    /// <summary>Lazily creates the shared database (once) and returns the generated session factory.</summary>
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
                // Not dropped on its own: it goes away with the server.
                var database = await PostgresDatabase.CreateAsync();
                await GoodbPostgres.EnsureCreatedAsync(database.ConnectionString);
                _factory = GoodbPostgres.CreateSessionFactory(database.ConnectionString);
            }
        }
        finally
        {
            Gate.Release();
        }

        return _factory;
    }

    /// <summary>Disposes the factory and the server, once every test has run.</summary>
    [After(Assembly)]
    public static async Task StopAsync()
    {
        try
        {
            if (_factory is not null)
            {
                await _factory.DisposeAsync();
            }

            // Before the server that they are in goes.
            await Databases.StopAsync();
        }
        finally
        {
            await PostgresServer.StopAsync();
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
