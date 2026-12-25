using System;
using System.Data;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The wait of one call for locks that other connections hold. All its attempts share the <c>Default Timeout</c>
/// of the connection string (0 is no limit), and a cancelled token ends it.
/// </summary>
/// <remarks>
/// The driver has a wait of its own, which blocks the thread, never looks at the token, and does not cover the
/// commit that SQLite makes when a statement with <c>RETURNING</c> is reset.
/// </remarks>
internal sealed class LockWait(SqliteConnection connection)
{
    private const int LongestPauseInMilliseconds = 100;

    private readonly TimeSpan _limit = TimeSpan.FromSeconds(connection.DefaultTimeout);

    private TimeSpan _waited;

    private bool Expired => _limit != TimeSpan.Zero && _waited >= _limit;

    /// <summary>Runs one SQL statement as soon as its lock is free.</summary>
    public ValueTask ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        UntilFreeAsync(
            () =>
                SqliteException.ThrowExceptionForRC(
                    raw.sqlite3_exec(connection.Handle, sql),
                    connection.Handle
                ),
            cancellationToken
        );

    /// <summary>Begins a transaction of the driver, which takes the write lock, as soon as it is free.</summary>
    public async ValueTask<SqliteTransaction> BeginTransactionAsync(
        CancellationToken cancellationToken
    )
    {
        SqliteTransaction? transaction = null;

        await UntilFreeAsync(
                () =>
                    transaction = DrivenBriefly(() => connection.BeginTransaction(deferred: false)),
                cancellationToken
            )
            .ConfigureAwait(false);

        return transaction!;
    }

    /// <summary>Commits a transaction of the driver as soon as no reader is in the way.</summary>
    public ValueTask CommitAsync(
        SqliteTransaction transaction,
        CancellationToken cancellationToken
    ) =>
        UntilFreeAsync(
            () =>
                DrivenBriefly(() =>
                {
                    transaction.Commit();
                    return transaction;
                }),
            cancellationToken
        );

    private async ValueTask UntilFreeAsync(Action attempt, CancellationToken cancellationToken)
    {
        for (var pause = 1; ; pause = Math.Min(pause * 2, LongestPauseInMilliseconds))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Disposing the session is how a caller can close the connection while its call waits.
            ObjectDisposedException.ThrowIf(connection.State != ConnectionState.Open, connection);
            var started = Stopwatch.GetTimestamp();

            try
            {
                attempt();
                return;
            }
            catch (SqliteException exception) when (IsBusy(exception) && !Expired)
            {
                await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
                _waited += Stopwatch.GetElapsedTime(started);
            }
        }
    }

    // The driver retries by itself for as long as the connection says; one second is the least it can be told, so
    // that is how late a cancelled token can be seen here.
    private TResult DrivenBriefly<TResult>(Func<TResult> call)
    {
        var timeout = connection.DefaultTimeout;
        connection.DefaultTimeout = 1;

        try
        {
            return call();
        }
        finally
        {
            connection.DefaultTimeout = timeout;
        }
    }

    // SQLITE_BUSY, or SQLITE_LOCKED of a shared cache; the low byte is the primary code.
    private static bool IsBusy(SqliteException exception) =>
        (exception.SqliteErrorCode & 0xFF) is raw.SQLITE_BUSY or raw.SQLITE_LOCKED;
}
