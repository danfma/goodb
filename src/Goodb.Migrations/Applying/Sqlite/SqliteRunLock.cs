using System.Collections.Concurrent;
using Goodb.Abstractions.Providers;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// The lock of <see cref="IRunLock"/> on SQLite, which has none of its own that lets others read while a run goes on:
/// a file beside the database, held open without sharing, which the system gives up with the process. A database that
/// is in memory is that of one process, and is locked in it.
/// </summary>
internal sealed class SqliteRunLock : IRunLock
{
    private const string Suffix = ".goodb-lock";

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> InMemory = new(
        StringComparer.Ordinal
    );

    private readonly IDisposable _held;
    private bool _isGivenUp;

    private SqliteRunLock(IDbSession session, IDisposable held)
    {
        Session = session;
        _held = held;
    }

    public IDbSession Session { get; }

    public string ExampleOfGivingUp => "a removal of the lock file";

    public string OtherCausesOfLoss => string.Empty;

    public static async ValueTask<SqliteRunLock> TakeAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    )
    {
        var session = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var files = await new SqliteCatalog(session)
                .TextsAsync(
                    "SELECT coalesce(file, '') FROM pragma_database_list WHERE name = 'main'",
                    cancellationToken
                )
                .ConfigureAwait(false);

            var file = files.Count == 0 ? string.Empty : files[0];

            var held =
                file.Length == 0
                    ? await HoldInMemoryAsync(cancellationToken).ConfigureAwait(false)
                    : await HoldFileAsync(file + Suffix, cancellationToken).ConfigureAwait(false);

            return new SqliteRunLock(session, held);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // While the file is open nothing takes it.
    public ValueTask<bool> IsHeldAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(!_isGivenUp);

    public async ValueTask ResetAsync(CancellationToken cancellationToken)
    {
        var catalog = new SqliteCatalog(Session);

        // What a 'sql' block of the migration before may have set, and temporary objects, which would stand before
        // the tables of the same name.
        foreach (var pragma in SqliteSessionReset.Statements)
        {
            await catalog.ExecuteAsync(pragma, cancellationToken).ConfigureAwait(false);
        }

        var temporary = await catalog
            .TextsAsync(SqliteSessionReset.TemporaryObjects, cancellationToken)
            .ConfigureAwait(false);

        foreach (var drop in temporary)
        {
            await catalog.ExecuteAsync(drop, cancellationToken).ConfigureAwait(false);
        }
    }

    // A second call does nothing.
    public async ValueTask DisposeAsync()
    {
        if (_isGivenUp)
        {
            return;
        }

        _isGivenUp = true;

        try
        {
            await Session.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _held.Dispose();
        }
    }

    // The file stays: a run that removed it could remove the one that another run has just opened.
    private static async ValueTask<IDisposable> HoldFileAsync(
        string path,
        CancellationToken cancellationToken
    )
    {
        while (true)
        {
            try
            {
                return new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None
                );
            }
            catch (IOException exception)
                when (exception is not (DirectoryNotFoundException or PathTooLongException))
            {
                await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async ValueTask<IDisposable> HoldInMemoryAsync(
        CancellationToken cancellationToken
    )
    {
        var gate = InMemory.GetOrAdd(string.Empty, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        return new Released(gate);
    }

    private sealed class Released(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
