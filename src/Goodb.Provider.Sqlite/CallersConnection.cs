using System.Data;
using Goodb.Core.Persistence;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// A connection that the application opened, with its transaction when it has one: what has to hold before anything is
/// sent over it, and what the session puts on it.
/// </summary>
internal sealed class CallersConnection
{
    private readonly SqliteConnection _connection;

    private readonly List<(SqliteDataReader Reader, SqliteCommand Command)> _readers = [];

    private bool _released;

    private CallersConnection(SqliteConnection connection, SqliteTransaction? transaction)
    {
        _connection = connection;
        Transaction = transaction;
    }

    public SqliteTransaction? Transaction { get; }

    /// <summary>Whether the session began a transaction or a savepoint, and has not ended it.</summary>
    public bool HasBegun { get; private set; }

    /// <summary>Whether a reader of the session runs.</summary>
    public bool IsReading => _readers.Count > 0;

    /// <summary>Whether the session was disposed.</summary>
    public bool IsReleased => Volatile.Read(ref _released);

    public bool IsOpen => _connection.State == ConnectionState.Open;

    private bool IsInTransaction => raw.sqlite3_get_autocommit(_connection.Handle) == 0;

    /// <summary>The statements of the unit that was begun last in the transaction of the application.</summary>
    public UnitSql Savepoint { get; private set; } = UnitSql.Transaction;

    /// <summary>Why the session rolled the whole transaction of the application back, if it did.</summary>
    public InvalidOperationException? Lost { get; set; }

    /// <summary>
    /// Whether the transaction that was given has ended. What the connection is in afterwards is the application's.
    /// </summary>
    public bool HasEnded => Transaction is { Connection: null };

    public UnitSql NextSavepoint() =>
        Savepoint = UnitSql.Savepoint(SavepointName.NextOf(_connection));

    public void UnitBegun() => HasBegun = true;

    public void UnitEnded() => HasBegun = false;

    public void ReadingStarted(SqliteDataReader reader, SqliteCommand command) =>
        _readers.Add((reader, command));

    public bool TakeReading(SqliteDataReader reader)
    {
        for (var i = _readers.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_readers[i].Reader, reader))
            {
                _readers.RemoveAt(i);

                return true;
            }
        }

        return false;
    }

    // The readers of paused enumerations would keep running on a connection that stays open.
    public void EndReaders()
    {
        for (var i = _readers.Count - 1; i >= 0; i--)
        {
            var (reader, command) = _readers[i];
            _readers.RemoveAt(i);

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

    public void Release() => Volatile.Write(ref _released, true);

    /// <exception cref="InvalidOperationException">Nothing can be sent.</exception>
    public void ThrowIfUnusable()
    {
        if (Lost is { } lost)
        {
            throw lost;
        }

        if (!IsOpen)
        {
            throw new InvalidOperationException("The connection is not open.");
        }

        if (!IsReading && ReaderProbe.IsRunning(_connection.Handle!))
        {
            throw new InvalidOperationException(
                "The connection is running a reader or a command. Finish it first."
            );
        }

        if (Transaction is null)
        {
            ThrowIfInAnotherTransaction();
        }
        else
        {
            ThrowIfEnded();
        }
    }

    private void ThrowIfInAnotherTransaction()
    {
        if (!HasBegun && IsInTransaction)
        {
            throw new InvalidOperationException(
                "The connection is in a transaction that the session was not given. Create the session with it."
            );
        }
    }

    private void ThrowIfEnded()
    {
        if (Transaction!.Connection is null)
        {
            throw new InvalidOperationException(
                "The transaction of the session has ended. Dispose the session with its transaction."
            );
        }

        // A statement run now would commit on its own, though the application holds a transaction.
        if (!IsInTransaction)
        {
            throw new InvalidOperationException(
                "SQLite rolled the transaction back after an error. Roll it back and run the whole unit of work again."
            );
        }
    }

    /// <summary>Takes a connection as it is, puts on it what the generated SQL needs, and leaves the rest.</summary>
    public static CallersConnection Adopt(
        SqliteConnection connection,
        SqliteTransaction? transaction
    )
    {
        ForeignKeys.ThrowIfRefused(connection.ConnectionString);

        if (transaction?.Connection is { } other && other != connection)
        {
            throw new ArgumentException(
                "The transaction is one of another connection.",
                nameof(transaction)
            );
        }

        var callers = new CallersConnection(connection, transaction);
        callers.ThrowIfUnusable();
        ForeignKeys.Enforce(connection, transaction);

        ConnectionFunctions.RegisterOnce(connection);

        return callers;
    }
}
