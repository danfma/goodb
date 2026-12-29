using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Provider.Sqlite.Locking;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The wait of one call for locks that other connections hold. All its attempts share the <c>Default Timeout</c>
/// of the connection string (0 is no limit), and a cancelled token ends it.
/// </summary>
/// <remarks>
/// The driver has a wait of its own, which blocks the thread, never looks at the token, and does not cover the
/// commit that SQLite makes when a statement with <c>RETURNING</c> is reset. So each attempt here goes to SQLite,
/// which answers at once. Within this process, writers share a FIFO <see cref="WriteQueueRegistry"/> so no session
/// starves behind others that write in a tight loop; external locks (readers or other processes) are polled with a
/// short bounded pause so no waiter falls behind.
/// </remarks>
internal sealed class LockWait(GuardedConnection connection)
{
    private const int LongestPauseInMilliseconds = 10;

    private readonly TimeSpan _limit = TimeSpan.FromSeconds(connection.DefaultTimeout);

    private TimeSpan _waited;

    private bool Expired => _limit != TimeSpan.Zero && _waited >= _limit;

    /// <summary>
    /// Acquires this session's FIFO write turn within the shared timeout budget when a shared queue applies. Throws
    /// <see cref="SqliteException"/> (<c>SQLITE_BUSY</c>) if the timeout elapses before a turn becomes available.
    /// </summary>
    public async ValueTask AcquireTurnAsync(
        SessionWriteTurn writeTurn,
        CancellationToken cancellationToken
    )
    {
        if (!connection.WaitsForLocks || connection.QueueKey is not { } key)
        {
            return;
        }

        var remaining = Remaining();
        var started = Stopwatch.GetTimestamp();

        var acquired = await writeTurn
            .TryAcquireAsync(WriteQueueRegistry.Default, key, remaining, cancellationToken)
            .ConfigureAwait(false);

        if (!acquired)
        {
            SqliteException.ThrowExceptionForRC(raw.SQLITE_BUSY, null);
        }

        _waited += Stopwatch.GetElapsedTime(started);
    }

    /// <summary>Begins or commits as soon as the lock that it needs is free.</summary>
    public async ValueTask ExecuteAsync(UnitStep step, CancellationToken cancellationToken)
    {
        for (var ceiling = 1; ; ceiling = Math.Min(ceiling * 2, LongestPauseInMilliseconds))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var started = Stopwatch.GetTimestamp();

            try
            {
                // Held for one attempt only: between two, another thread can roll back or close the connection, which
                // is how a caller gives up a waiting call.
                connection.Run(step);

                return;
            }
            catch (SqliteException exception)
                when (connection.WaitsForLocks && IsBusy(exception) && !Expired)
            {
                var delay = NextDelay(ceiling);

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                _waited += Stopwatch.GetElapsedTime(started);
            }
        }
    }

    private TimeSpan Remaining()
    {
        if (_limit == TimeSpan.Zero)
        {
            return Timeout.InfiniteTimeSpan;
        }

        var left = _limit - _waited;

        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private TimeSpan NextDelay(int ceilingInMilliseconds)
    {
        var pauseInMilliseconds =
            ceilingInMilliseconds <= 1 ? 1 : Random.Shared.Next(1, ceilingInMilliseconds + 1);

        var delay = TimeSpan.FromMilliseconds(pauseInMilliseconds);

        if (_limit == TimeSpan.Zero)
        {
            return delay;
        }

        var left = _limit - _waited;

        return left > TimeSpan.Zero && left < delay ? left : delay;
    }

    // SQLITE_BUSY, or SQLITE_LOCKED of a shared cache; the low byte is the primary code.
    private static bool IsBusy(SqliteException exception) =>
        (exception.SqliteErrorCode & 0xFF) is raw.SQLITE_BUSY or raw.SQLITE_LOCKED;
}
