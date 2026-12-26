using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using Microsoft.Data.Sqlite;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A SQLite database in a file of its own, in the default journal mode: the one that makes a commit wait for the
/// readers, which a shared in-memory database never does.
/// </summary>
internal sealed class SqliteFileDatabase : IAsyncDisposable
{
    private readonly DirectoryInfo _directory;

    private SqliteFileDatabase(
        DirectoryInfo directory,
        string connectionString,
        SessionOptions sessionOptions
    )
    {
        _directory = directory;
        ConnectionString = connectionString;
        Factory = GoodbSqlite.CreateSessionFactory(connectionString, sessionOptions);
        DataSource = GoodbSqlite.CreateDataSource(connectionString, sessionOptions);
    }

    public string ConnectionString { get; }

    public ISessionFactory Factory { get; }

    /// <summary>For statements that no generated unit writes.</summary>
    public IDataSource DataSource { get; }

    public static async Task<SqliteFileDatabase> CreateAsync(
        string options = "",
        bool logged = false
    )
    {
        var directory = Directory.CreateTempSubdirectory("goodb-lock-");

        var connectionString =
            $"Data Source={Path.Combine(directory.FullName, "db.sqlite")};{options}";

        var database = new SqliteFileDatabase(
            directory,
            connectionString,
            RecordedLog.OptionsWhen(logged)
        );
        await GoodbSqlite.EnsureCreatedAsync(connectionString);

        return database;
    }

    /// <summary>Widgets of one name, for a query that has more than one row to stop on.</summary>
    public async Task SeedAsync(params Guid[] ids)
    {
        await using var session = await Factory.OpenSessionAsync();

        foreach (var id in ids)
        {
            await session.CreateWidget(id, "seeded", 1);
        }
    }

    /// <summary>A session stopped on the first row of a query, which keeps its read lock until disposed.</summary>
    public async Task<IAsyncDisposable> HoldReadLockAsync()
    {
        var session = await Factory.OpenSessionAsync();
        var rows = session.WidgetsByName("seeded").GetAsyncEnumerator();

        if (!await rows.MoveNextAsync())
        {
            throw new InvalidOperationException("There is no row to stop on.");
        }

        return new ReadLock(session, rows);
    }

    public async Task<int?> QuantityOfAsync(Guid id)
    {
        await using var session = await Factory.OpenSessionAsync();
        var widget = await session.GetAsync<Widget>(id);

        return widget?.Quantity;
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        await DataSource.DisposeAsync();

        await using (var connection = new SqliteConnection(ConnectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        _directory.Delete(recursive: true);
    }

    private sealed class ReadLock(ISession session, IAsyncEnumerator<Widget> rows)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await rows.DisposeAsync();
            await session.DisposeAsync();
        }
    }
}
