using System;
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
/// commit that SQLite makes when a statement with <c>RETURNING</c> is reset. So each attempt here goes to SQLite,
/// which answers at once. Within this process, writers share a FIFO <see cref="WriteQueue"/> so no session starves
/// behind others that write in a tight loop; external locks (readers or other processes) are polled with a short
/// bounded pause so no waiter falls behind.
/// </remarks>
internal sealed class LockWait(GuardedConnection connection)
{
    private const int LongestPauseInMilliseconds = 10;

    private readonly TimeSpan _limit = TimeSpan.FromSeconds(connection.DefaultTimeout);

    private TimeSpan _waited;

    private bool Expired => _limit != TimeSpan.Zero && _waited >= _limit;

    /// <summary>
    /// Acquires this session's FIFO write turn within the shared timeout budget, or <see langword="null"/> when no
    /// shared queue applies or the timeout elapsed (in which case the subsequent SQLite attempt throws the real busy
    /// error).
    /// </summary>
    public async ValueTask<WriteTurn?> AcquireTurnAsync(CancellationToken cancellationToken)
    {
        if (!connection.WaitsForLocks)
        {
            return null;
        }

        if (connection.WriteQueueKey() is not { } key)
        {
            return null;
        }

        var remaining = Remaining();

        if (remaining < TimeSpan.Zero)
        {
            return null;
        }

        var started = Stopwatch.GetTimestamp();

        var turn = await WriteQueue
            .AcquireAsync(key, remaining, cancellationToken)
            .ConfigureAwait(false);

        if (turn is null)
        {
            _waited = _limit;
        }
        else
        {
            _waited += Stopwatch.GetElapsedTime(started);
        }

        return turn;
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
            return TimeSpan.Zero;
        }

        var left = _limit - _waited;

        return left > TimeSpan.Zero ? left : TimeSpan.FromTicks(-1);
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
