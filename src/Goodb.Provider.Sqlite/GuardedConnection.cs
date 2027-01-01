using System.Collections.Generic;
using System.Data;
using System.Threading;
using Goodb.Abstractions.Querying;
using Goodb.Core.Persistence;
using Goodb.Provider.Sqlite.Io;
using Goodb.Provider.Sqlite.Locking;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The connection of a session and the lock of its uses: every step of a statement (its start, each row read, and its
/// cleanup), an attempt of a wait, a rollback, and the close go through here under that lock. The close therefore
/// waits for the step that runs and never races with a reader or command on the same connection, while a caller paused
/// between rows holds no lock.
/// </summary>
/// <remarks>
/// A struct, so that a session allocates the lock and nothing else for it. Copies share both. A connection of the
/// application is not closed here, and nothing is rolled back on it that was not begun here, but when a unit cannot be
/// rolled back alone: its whole transaction then is, and the connection closed if that fails.
/// </remarks>
internal readonly struct GuardedConnection
{
    private readonly SqliteConnection _connection;
    private readonly CallersConnection? _callers;
    private readonly WriteQueueKey? _queueKey;
    private readonly Lock _use;

    public GuardedConnection(SqliteConnection connection, CallersConnection? callers = null)
    {
        _connection = connection;
        _callers = callers;
        _queueKey = callers?.Transaction is not null ? null : WriteQueueKey.From(connection);
        _use = new Lock();
    }

    /// <summary>
    /// Whether a lock of another connection may be what stands in the way of beginning or committing. A savepoint takes none:
    /// it is refused for a statement of the same connection, which nobody ends while this one waits.
    /// </summary>
    public bool WaitsForLocks => !InCallersTransaction;

    /// <summary>Whether the application gave it, and it stays open.</summary>
    public bool IsCallers => _callers is not null;

    /// <summary>Whether it is in a transaction of the application, where a unit is a savepoint.</summary>
    public bool InCallersTransaction => _callers?.Transaction is not null;

    private UnitSql Unit => InCallersTransaction ? _callers!.Savepoint : UnitSql.Transaction;

    /// <summary>The <c>Default Timeout</c> of the connection string, in seconds.</summary>
    public int DefaultTimeout => _connection.DefaultTimeout;

    /// <summary>
    /// Identifies the database shared with other connections in this process for fair write queuing, or
    /// <see langword="null"/> for private in-memory and temporary databases.
    /// </summary>
    public WriteQueueKey? QueueKey => _queueKey;

    /// <summary>Whether it is closed, asked without waiting for what is using it.</summary>
    public bool IsClosed => !IsOpen;

    /// <summary>Whether it is open and SQLite has no transaction on it. A closed one answers no.</summary>
    public bool IsOpenWithoutTransaction
    {
        get
        {
            lock (_use)
            {
                return IsOpen && raw.sqlite3_get_autocommit(_connection.Handle) != 0;
            }
        }
    }

    /// <summary>Whether the session was disposed, which leaves a connection of the application open.</summary>
    public bool IsReleased => _callers is { IsReleased: true };

    private bool IsOpen => !IsReleased && _connection.State == ConnectionState.Open;

    /// <summary>
    /// Keeps the other uses out until the scope is disposed, for a caller that has to check something and run a
    /// statement with nothing in between.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The connection is closed.</exception>
    public Lock.Scope Hold()
    {
        var scope = _use.EnterScope();

        if (!IsOpen)
        {
            scope.Dispose();
            throw new ObjectDisposedException(_connection.GetType().FullName);
        }

        return scope;
    }

    /// <exception cref="ObjectDisposedException">The connection is closed.</exception>
    public void ThrowIfClosed() => Hold().Dispose();

    /// <summary>
    /// Asked of a connection of the application only, which may have been used, or ended its transaction, since the last
    /// call.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing can be sent.</exception>
    public void ThrowIfUnusable()
    {
        if (_callers is null)
        {
            return;
        }

        lock (_use)
        {
            _callers.ThrowIfUnusable();
        }
    }

    /// <summary>Sets a savepoint inside what was begun.</summary>
    public UnitSql SetCheckpoint()
    {
        using var held = Hold();
        var checkpoint = UnitSql.Savepoint(SavepointName.NextOf(_connection));
        Execute(checkpoint.Begin);

        return checkpoint;
    }

    public void ReleaseCheckpoint(UnitSql checkpoint)
    {
        using var held = Hold();
        Execute(checkpoint.Commit);
    }

    /// <summary>Undoes what was done since a savepoint.</summary>
    /// <returns>
    /// The error that says that it cannot be rolled back to, after which nothing of the transaction is to be kept: one of
    /// the application is rolled back here, as <see cref="RollBack"/> does. Null when rolled back.
    /// </returns>
    public InvalidOperationException? RollBackTo(UnitSql checkpoint)
    {
        lock (_use)
        {
            // Closed, or its transaction ended: the savepoint went with it.
            if (!IsOpen || _callers is { HasEnded: true })
            {
                return null;
            }

            if (raw.sqlite3_exec(_connection.Handle, checkpoint.Rollback) == raw.SQLITE_OK)
            {
                raw.sqlite3_exec(_connection.Handle, checkpoint.Release!);

                return null;
            }

            if (_callers is null)
            {
                return new InvalidOperationException(
                    "The savepoint of the block is gone, as when SQLite rolled the transaction back after an error. "
                        + "Roll the transaction back and run the whole unit of work again."
                );
            }

            var lost = RollBackWholeTransaction();
            _callers.UnitEnded();

            return lost;
        }
    }

    /// <summary>Makes one attempt at beginning, or at committing what was begun.</summary>
    public void Run(UnitStep step)
    {
        using var held = Hold();

        var unit =
            step == UnitStep.Begin && InCallersTransaction ? _callers!.NextSavepoint() : Unit;

        var sql = step == UnitStep.Begin ? unit.Begin : unit.Commit;
        var code = raw.sqlite3_exec(_connection.Handle, sql);
        SqliteException.ThrowExceptionForRC(code, _connection.Handle);

        if (step == UnitStep.Begin)
        {
            _callers?.UnitBegun();
        }
        else
        {
            _callers?.UnitEnded();
        }
    }

    /// <summary>
    /// Begins a transaction in which SQLite refuses every write. It is deferred, which is safe where nothing writes: it
    /// takes no lock before it reads, and never asks for that of a writer.
    /// </summary>
    /// <param name="turnedWritesOff">
    /// Set when it is this that made the connection refuse them, for <see cref="AllowWrites"/> to undo.
    /// </param>
    public void BeginReading(ref bool turnedWritesOff)
    {
        using var held = Hold();
        var refusedWrites = RefusesWrites();
        Execute("BEGIN");
        _callers?.UnitBegun();

        if (refusedWrites)
        {
            return;
        }

        try
        {
            Execute("PRAGMA query_only = ON");
            turnedWritesOff = true;
        }
        catch
        {
            RollBack();
            throw;
        }
    }

    /// <summary>
    /// Leaves the connection as it was before <see cref="BeginReading"/>: the setting is of the connection and not of the
    /// transaction, so the next session of the pool, or the application, would find it.
    /// </summary>
    public void AllowWrites(ref bool turnedWritesOff)
    {
        lock (_use)
        {
            if (!turnedWritesOff)
            {
                return;
            }

            turnedWritesOff = false;

            var isUndone =
                IsOpen
                && raw.sqlite3_exec(_connection.Handle, "PRAGMA query_only = OFF") == raw.SQLITE_OK;

            // An application that closed its connection first has given it back to the pool as it was, and nothing
            // reaches it there.
            if (!isUndone)
            {
                SqliteConnection.ClearPool(_connection);
            }
        }
    }

    /// <summary>
    /// Forgets what was begun here once SQLite ended it by itself, so that a transaction that the application begins
    /// afterwards is not taken for it.
    /// </summary>
    public void ForgetRolledBackUnit()
    {
        if (_callers is null)
        {
            return;
        }

        lock (_use)
        {
            if (IsOpen && raw.sqlite3_get_autocommit(_connection.Handle) != 0)
            {
                _callers.UnitEnded();
            }
        }
    }

    public SqliteCommand CreateCommand(SqlStatement statement)
    {
        using var held = Hold();
        var command = _connection.CreateCommand();
        command.CommandText = statement.Sql;
        command.Transaction = _callers?.Transaction;
        statement.BindParameters?.Invoke(new SqliteParameterWriter(command.Parameters));

        return command;
    }

    // The driver runs a statement on the calling thread, so these are not asynchronous.
    public int Count(SqlStatement statement, CancellationToken cancellationToken)
    {
        using var held = Hold();
        using var command = CreateCommand(statement);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            // The driver counts -1 for a statement that changes no row by itself, as the call of a function (110).
            return Math.Max(0, command.ExecuteNonQuery());
        }
        finally
        {
            ForgetRolledBackUnit();
        }
    }

    public IReadOnlyList<TRow> ReadAll<TRow>(
        SqlStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    )
    {
        using var held = Hold();
        using var command = CreateCommand(statement);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var reader = command.ExecuteReader();
            var fieldReader = new SqliteFieldReader(reader);
            var all = default(List<TRow>);

            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                (all ??= []).Add(materialize(fieldReader));
            }

            return all is null ? [] : all;
        }
        finally
        {
            ForgetRolledBackUnit();
        }
    }

    // The first step of a statement makes all of its changes, the rows of a RETURNING included.
    public SqliteDataReader StartReading(SqliteCommand command, CancellationToken cancellationToken)
    {
        using var held = Hold();
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var reader = command.ExecuteReader();
            _callers?.ReadingStarted(reader, command);

            return reader;
        }
        finally
        {
            ForgetRolledBackUnit();
        }
    }

    /// <summary>
    /// Advances <paramref name="reader"/> by one row and materializes it under the connection lock, so a concurrent
    /// <see cref="Close"/> cannot dispose the reader or its statement mid-step or mid-read.
    /// </summary>
    public bool ReadNext<TRow>(
        SqliteDataReader reader,
        SqliteFieldReader fieldReader,
        RowMaterializer<TRow> materialize,
        out TRow row,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var held = Hold();
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!reader.Read())
            {
                row = default!;

                return false;
            }

            row = materialize(fieldReader);

            return true;
        }
        finally
        {
            ForgetRolledBackUnit();
        }
    }

    /// <summary>
    /// Unregisters and disposes a streaming reader and its command under the connection lock so a concurrent
    /// <see cref="Close"/> never races over <c>SqliteConnection._commands</c> or <c>sqlite3_stmt</c>.
    /// </summary>
    public void FinishReading(SqliteDataReader reader, SqliteCommand command)
    {
        lock (_use)
        {
            if (_callers is not null)
            {
                if (!_callers.TakeReading(reader) || !IsOpen)
                {
                    return;
                }
            }
            else if (!IsOpen)
            {
                return;
            }

            try
            {
                reader.Dispose();
            }
            finally
            {
                command.Dispose();
            }
        }
    }

    /// <summary>Undoes what was begun here, if anything is left of it.</summary>
    /// <returns>
    /// The error that says that the unit could not be undone alone, and that the whole transaction was rolled back
    /// instead, or null.
    /// </returns>
    public InvalidOperationException? RollBack()
    {
        lock (_use)
        {
            // On its own connection whatever is open goes; on one of the application, only what was begun here.
            // A unit of a transaction that has ended went with it.
            var isOurs = _callers is null || (_callers.HasBegun && !_callers.HasEnded);

            var lost =
                isOurs && IsOpen && raw.sqlite3_get_autocommit(_connection.Handle) == 0
                    ? Undo()
                    : null;

            _callers?.UnitEnded();

            return lost;
        }
    }

    private bool RefusesWrites()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "PRAGMA query_only";
        using var reader = command.ExecuteReader();

        return reader.Read() && reader.GetBoolean(0);
    }

    private void Execute(string sql)
    {
        var code = raw.sqlite3_exec(_connection.Handle, sql);
        SqliteException.ThrowExceptionForRC(code, _connection.Handle);
    }

    // Some errors end the transaction by themselves, and a closed connection has nothing left to roll back. The
    // results are not looked at, for the error that brought a caller here is the one it has to see, but for one: a
    // savepoint that cannot be rolled back to leaves work that a commit of the application would keep.
    private InvalidOperationException? Undo()
    {
        var unit = Unit;

        if (raw.sqlite3_exec(_connection.Handle, unit.Rollback) == raw.SQLITE_OK)
        {
            if (unit.Release is { } release)
            {
                raw.sqlite3_exec(_connection.Handle, release);
            }

            return null;
        }

        if (unit.Release is null)
        {
            return null;
        }

        return RollBackWholeTransaction();
    }

    private InvalidOperationException RollBackWholeTransaction()
    {
        var lost = new InvalidOperationException(
            "A unit could not be rolled back, for its savepoint is gone. Goodb rolled the whole transaction back, so "
                + "that nothing of it was saved. Dispose the transaction and the session, and run the whole unit of work "
                + "again."
        );

        // Kept first: what follows can fail, and the session is not to be used again either way.
        _callers!.Lost = lost;
        raw.sqlite3_exec(_connection.Handle, UnitSql.Transaction.Rollback);

        // Closing rolls back what that statement could not.
        if (raw.sqlite3_get_autocommit(_connection.Handle) == 0)
        {
            _connection.Close();
        }

        return lost;
    }

    /// <summary>Rolls back and closes, with no other use in between.</summary>
    /// <param name="inTransaction">What the session remembers of its transaction, which ends here.</param>
    /// <param name="turnedWritesOff">As for <see cref="AllowWrites"/>.</param>
    /// <returns>As <see cref="RollBack"/>.</returns>
    public InvalidOperationException? Close(ref bool inTransaction, ref bool turnedWritesOff)
    {
        // The driver closes on the calling thread, so nothing is given up by not awaiting it.
        lock (_use)
        {
            try
            {
                inTransaction = false;

                // First: SQLite refuses to release a savepoint while a write is pending.
                // The unit is undone also when a reader cannot be ended, and a transaction that is lost with it is what
                // the caller has to hear.
                try
                {
                    _callers?.EndReaders();
                }
                catch
                {
                    if (RollBack() is { } lost)
                    {
                        throw lost;
                    }

                    throw;
                }

                return RollBack();
            }
            finally
            {
                AllowWrites(ref turnedWritesOff);

                if (_callers is null)
                {
                    _connection.Dispose();
                }
                else
                {
                    _callers.Release();
                }
            }
        }
    }
}
