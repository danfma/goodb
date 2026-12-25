using System.Collections.Generic;
using System.Data;
using System.Threading;
using Goodb.Abstractions.Querying;
using Goodb.Provider.Sqlite.Io;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The connection of a session and the lock of its uses: whatever another thread must not cut into, an attempt of a
/// wait, the start of a statement, a rollback, the close, goes through here under that lock. The close therefore
/// waits for the one that runs. The rows that a query gives after its first step are read without it.
/// </summary>
/// <remarks>A struct, so that a session allocates the lock and nothing else for it. Copies share both.</remarks>
internal readonly struct GuardedConnection
{
    private readonly SqliteConnection _connection;
    private readonly Lock _use;

    public GuardedConnection(SqliteConnection connection)
    {
        _connection = connection;
        _use = new Lock();
    }

    /// <summary>The <c>Default Timeout</c> of the connection string, in seconds.</summary>
    public int DefaultTimeout => _connection.DefaultTimeout;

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

    private bool IsOpen => _connection.State == ConnectionState.Open;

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

    /// <summary>Makes one attempt at a SQL statement that has no parameter and gives no row.</summary>
    public void Run(string sql)
    {
        using var held = Hold();
        var code = raw.sqlite3_exec(_connection.Handle, sql);
        SqliteException.ThrowExceptionForRC(code, _connection.Handle);
    }

    public SqliteCommand CreateCommand(PreparedStatement statement)
    {
        using var held = Hold();
        var command = _connection.CreateCommand();
        command.CommandText = statement.Sql;
        statement.BindParameters?.Invoke(new SqliteParameterWriter(command.Parameters));

        return command;
    }

    // The driver runs a statement on the calling thread, so these are not asynchronous.
    public int Count(PreparedStatement statement, CancellationToken cancellationToken)
    {
        using var held = Hold();
        using var command = CreateCommand(statement);
        cancellationToken.ThrowIfCancellationRequested();

        return command.ExecuteNonQuery();
    }

    public List<TRow> ReadAll<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    )
    {
        using var held = Hold();
        using var command = CreateCommand(statement);
        cancellationToken.ThrowIfCancellationRequested();
        using var reader = command.ExecuteReader();
        var fieldReader = new SqliteFieldReader(reader);
        var all = new List<TRow>();

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            all.Add(materialize(fieldReader));
        }

        return all;
    }

    // The first step of a statement makes all of its changes, the rows of a RETURNING included.
    public SqliteDataReader StartReading(SqliteCommand command, CancellationToken cancellationToken)
    {
        using var held = Hold();
        cancellationToken.ThrowIfCancellationRequested();

        return command.ExecuteReader();
    }

    // Some errors end the transaction by themselves, and a closed connection has nothing left to roll back. The
    // result is not looked at: the error that brought a caller here is the one it has to see.
    public void RollBack()
    {
        lock (_use)
        {
            if (IsOpen && raw.sqlite3_get_autocommit(_connection.Handle) == 0)
            {
                raw.sqlite3_exec(_connection.Handle, "ROLLBACK");
            }
        }
    }

    /// <summary>Rolls back and closes, with no other use in between.</summary>
    /// <param name="inTransaction">What the session remembers of its transaction, which ends here.</param>
    public void Close(ref bool inTransaction)
    {
        // The driver closes on the calling thread, so nothing is given up by not awaiting it.
        lock (_use)
        {
            try
            {
                inTransaction = false;
                RollBack();
            }
            finally
            {
                _connection.Dispose();
            }
        }
    }
}
