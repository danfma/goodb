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

    // The databases in memory share one: they cannot be told apart by a name.
    private static readonly SemaphoreSlim InMemory = new(1, 1);

    private readonly IDisposable? _held;
    private bool _isGivenUp;

    private SqliteRunLock(IDbSession session, IDisposable? held)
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

    /// <summary>
    /// The same for a database that nobody else has: it holds nothing, as the lock of the databases in memory may be
    /// that of the history whose run asks.
    /// </summary>
    public static async ValueTask<SqliteRunLock> OfEmptyAsync(
        IDataSource dataSource,
        CancellationToken cancellationToken
    ) => new(await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false), held: null);

    // While the file is open no other run opens it. One that is deleted meanwhile is not noticed, since the system does not
    // say so everywhere: the next run then makes a new one. The history and the lock of SQLite itself still let one of two
    // runs of a migration in a transaction pass, and not of one without.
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
            _held?.Dispose();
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
            catch (IOException exception) when (IsOfAHeldFile(exception))
            {
                await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async ValueTask<IDisposable> HoldInMemoryAsync(
        CancellationToken cancellationToken
    )
    {
        await InMemory.WaitAsync(cancellationToken).ConfigureAwait(false);

        return new Released(InMemory);
    }

    // EWOULDBLOCK of Linux and of macOS, and the sharing and lock violations of Windows. Any other failure, as of a
    // disk, would not pass by waiting.
    private static bool IsOfAHeldFile(IOException failure) =>
        failure.HResult is 11 or 35 or unchecked((int)0x80070020) or unchecked((int)0x80070021);

    private sealed class Released(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
