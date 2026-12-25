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
/// commit that SQLite makes when a statement with <c>RETURNING</c> is reset. So each attempt here goes to SQLite,
/// which answers at once.
/// </remarks>
internal sealed class LockWait(SqliteConnection connection, Lock connectionUse)
{
    private const int LongestPauseInMilliseconds = 100;

    private readonly TimeSpan _limit = TimeSpan.FromSeconds(connection.DefaultTimeout);

    private TimeSpan _waited;

    private bool Expired => _limit != TimeSpan.Zero && _waited >= _limit;

    /// <summary>Runs one SQL statement as soon as its lock is free.</summary>
    public async ValueTask ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        for (var pause = 1; ; pause = Math.Min(pause * 2, LongestPauseInMilliseconds))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var started = Stopwatch.GetTimestamp();

            try
            {
                Attempt(sql);

                return;
            }
            catch (SqliteException exception) when (IsBusy(exception) && !Expired)
            {
                await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
                _waited += Stopwatch.GetElapsedTime(started);
            }
        }
    }

    // Under the lock of the session, so that another thread cannot roll back or close the connection in the middle
    // of it: between two attempts it can, which is how a caller gives up a waiting call.
    private void Attempt(string sql)
    {
        lock (connectionUse)
        {
            ObjectDisposedException.ThrowIf(connection.State != ConnectionState.Open, connection);
            var code = raw.sqlite3_exec(connection.Handle, sql);
            SqliteException.ThrowExceptionForRC(code, connection.Handle);
        }
    }

    // SQLITE_BUSY, or SQLITE_LOCKED of a shared cache; the low byte is the primary code.
    private static bool IsBusy(SqliteException exception) =>
        (exception.SqliteErrorCode & 0xFF) is raw.SQLITE_BUSY or raw.SQLITE_LOCKED;
}
