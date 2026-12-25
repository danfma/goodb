using System.Collections.Generic;
using System.Data;
using System.Runtime.CompilerServices;
using System.Threading;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Provider.Sqlite.Io;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>An <see cref="IDbSession"/> over a <see cref="SqliteConnection"/> and its active transaction, if any.
/// The transaction is not one of the driver, whose BEGIN and COMMIT block the thread while they wait.</summary>
internal sealed class SqliteSession(SqliteConnection connection) : IDbSession
{
    // Held for each use of the connection that another thread must not cut into: an attempt of a wait, the start of
    // a statement, a rollback, the close. The close therefore waits for the one that runs. The rows that a query
    // gives after its first step are read without it.
    private readonly Lock _connectionUse = new();

    private bool _inTransaction;
    private int _exclusiveCallRunning;

    public DialectId Dialect => DialectId.Sqlite;

    // Immediate, not deferred: the write lock is taken at the start, where it can be waited for. Two deferred
    // transactions that read and then write block each other in a way no wait solves.
    public async ValueTask BeginAsync(CancellationToken cancellationToken = default)
    {
        EnterTransactionCall();

        try
        {
            if (_inTransaction)
            {
                throw new InvalidOperationException(
                    "The session is already in a transaction. Commit or roll it back before beginning another."
                );
            }

            await new LockWait(connection, _connectionUse)
                .ExecuteAsync("BEGIN IMMEDIATE", cancellationToken)
                .ConfigureAwait(false);

            _inTransaction = true;
        }
        finally
        {
            LeaveTransactionCall();
        }
    }

    public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        if (!_inTransaction)
        {
            // A begin or a write that has not ended leaves nothing to commit yet: this is a second call.
            ThrowIfInTransactionCall();

            return;
        }

        EnterTransactionCall();

        try
        {
            ThrowIfRolledBackBySqlite();

            await new LockWait(connection, _connectionUse)
                .ExecuteAsync("COMMIT", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqliteException exception) when (!_inTransaction)
        {
            throw new InvalidOperationException(
                "The transaction was rolled back while its commit was waiting.",
                exception
            );
        }
        finally
        {
            EndTransaction();
            LeaveTransactionCall();
        }
    }

    // Not refused while a commit waits: with disposing the session, it is how a caller gives that commit up, which
    // then fails.
    public ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (!_inTransaction)
        {
            return ValueTask.CompletedTask;
        }

        EndTransaction();

        return cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled(cancellationToken)
            : ValueTask.CompletedTask;
    }

    public async ValueTask<int> ExecuteAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken = default
    )
    {
        var joinsTransaction = _inTransaction;

        if (CommitsOnItsOwn(statement))
        {
            return await CommitWhenFreeAsync(
                    () => Count(statement, cancellationToken),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        lock (_connectionUse)
        {
            ThrowIfNotItsTurn(joinsTransaction);

            return Count(statement, cancellationToken);
        }
    }

    // A read is handed to the driver as it is, with no iterator of its own around it.
    public IAsyncEnumerable<TRow> QueryAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    ) =>
        IsWrite(statement.Sql)
            ? WriteAsync(statement, materialize, cancellationToken)
            : StreamAsync(statement, materialize, cancellationToken);

    public ValueTask DisposeAsync()
    {
        // The driver closes on the calling thread, so nothing is given up by not awaiting it.
        lock (_connectionUse)
        {
            try
            {
                // The transaction of a write that is still waiting counts too: closing the connection would hand
                // it to the pool with its lock.
                EndTransaction();
            }
            finally
            {
                connection.Dispose();
            }
        }

        return ValueTask.CompletedTask;
    }

    private void EndTransaction()
    {
        _inTransaction = false;
        RollBackUnlessSqliteDid();
    }

    // Some errors, and a conflict clause of ROLLBACK, end the transaction by themselves. A statement run after that
    // would commit on its own.
    private void ThrowIfRolledBackBySqlite()
    {
        lock (_connectionUse)
        {
            if (
                _inTransaction
                && connection.State == ConnectionState.Open
                && raw.sqlite3_get_autocommit(connection.Handle) != 0
            )
            {
                throw new InvalidOperationException(
                    "SQLite rolled the transaction back after an error. Roll it back and run the whole unit of work "
                        + "again."
                );
            }
        }
    }

    // SQLite would commit a write outside a transaction when its statement ends, and a statement with RETURNING
    // ends when it is reset, where nothing waits for the readers. So the write gets a transaction of its own.
    private bool CommitsOnItsOwn(PreparedStatement statement) =>
        !_inTransaction && IsWrite(statement.Sql);

    private async ValueTask<TResult> CommitWhenFreeAsync<TResult>(
        Func<TResult> write,
        CancellationToken cancellationToken
    )
    {
        EnterTransactionCall();

        try
        {
            var wait = new LockWait(connection, _connectionUse);
            await wait.ExecuteAsync("BEGIN IMMEDIATE", cancellationToken).ConfigureAwait(false);

            try
            {
                var result = write();
                await wait.ExecuteAsync("COMMIT", cancellationToken).ConfigureAwait(false);

                return result;
            }
            catch
            {
                RollBackUnlessSqliteDid();
                throw;
            }
        }
        finally
        {
            LeaveTransactionCall();
        }
    }

    // A call that begins or commits a transaction, or writes in one of its own, is the only call of the session
    // until it ends: another one would run inside that transaction, and report a success that it may still take back.
    private void EnterTransactionCall()
    {
        if (Interlocked.CompareExchange(ref _exclusiveCallRunning, 1, 0) != 0)
        {
            throw SecondCall();
        }
    }

    private void LeaveTransactionCall() => Volatile.Write(ref _exclusiveCallRunning, 0);

    private void ThrowIfInTransactionCall()
    {
        if (Volatile.Read(ref _exclusiveCallRunning) != 0)
        {
            throw SecondCall();
        }
    }

    // Some errors end the transaction by themselves. The result is not looked at: the error that brought us here
    // is the one the caller has to see.
    private void RollBackUnlessSqliteDid()
    {
        lock (_connectionUse)
        {
            // A closed connection has nothing to roll back: the session did it before closing.
            if (
                connection.State == ConnectionState.Open
                && raw.sqlite3_get_autocommit(connection.Handle) == 0
            )
            {
                raw.sqlite3_exec(connection.Handle, "ROLLBACK");
            }
        }
    }

    // The driver runs a statement on the calling thread, so these are not asynchronous.
    private int Count(PreparedStatement statement, CancellationToken cancellationToken)
    {
        lock (_connectionUse)
        {
            using var command = CreateCommand(statement);
            cancellationToken.ThrowIfCancellationRequested();

            return command.ExecuteNonQuery();
        }
    }

    private List<TRow> ReadAll<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    )
    {
        lock (_connectionUse)
        {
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
    }

    // Outside a transaction the rows of a write are all read before it commits, and given only after it did. Which
    // of the two it is, is decided here: when the enumeration starts, not when the query was created.
    private async IAsyncEnumerable<TRow> WriteAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        if (_inTransaction)
        {
            var rows = StreamAsync(statement, materialize, cancellationToken);

            await foreach (var row in rows.ConfigureAwait(false))
            {
                yield return row;
            }

            yield break;
        }

        var written = await CommitWhenFreeAsync(
                () => ReadAll(statement, materialize, cancellationToken),
                cancellationToken
            )
            .ConfigureAwait(false);

        foreach (var row in written)
        {
            yield return row;
        }
    }

    private async IAsyncEnumerable<TRow> StreamAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        var joinsTransaction = _inTransaction;
        ThrowIfInTransactionCall();
        await using var command = CreateCommand(statement);
        await using var reader = StartReading(command, joinsTransaction, cancellationToken);
        var fieldReader = new SqliteFieldReader(reader);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return materialize(fieldReader);
        }
    }

    private SqliteCommand CreateCommand(PreparedStatement statement)
    {
        lock (_connectionUse)
        {
            ThrowIfClosed();
            ThrowIfRolledBackBySqlite();
            var command = connection.CreateCommand();
            command.CommandText = statement.Sql;
            statement.BindParameters?.Invoke(new SqliteParameterWriter(command.Parameters));

            return command;
        }
    }

    // The first step of a statement makes all of its changes, the rows of a RETURNING included.
    private SqliteDataReader StartReading(
        SqliteCommand command,
        bool joinsTransaction,
        CancellationToken cancellationToken
    )
    {
        lock (_connectionUse)
        {
            ThrowIfClosed();
            ThrowIfNotItsTurn(joinsTransaction);
            cancellationToken.ThrowIfCancellationRequested();

            return command.ExecuteReader();
        }
    }

    // Asked under the lock that the statement starts in: another thread may have begun or ended a transaction
    // since the call came, and the statement would run on the wrong side of it.
    private void ThrowIfNotItsTurn(bool joinsTransaction)
    {
        // A disposed session ended its transaction too, and that is what the caller has to hear.
        ThrowIfClosed();
        ThrowIfInTransactionCall();

        if (joinsTransaction != _inTransaction)
        {
            throw new InvalidOperationException(
                "The transaction of the session changed before the statement could run. A session runs one call at "
                    + "a time."
            );
        }
    }

    private void ThrowIfClosed() =>
        ObjectDisposedException.ThrowIf(connection.State != ConnectionState.Open, connection);

    private static InvalidOperationException SecondCall() =>
        new(
            "The session is in the middle of a call that writes, begins or commits. A session runs one call at a "
                + "time; open another session for a second one."
        );

    // The writes the generator renders start with their verb. SQL written by hand that starts otherwise, with a
    // comment or WITH, is left to the driver.
    private static bool IsWrite(string sql)
    {
        var text = sql.AsSpan().TrimStart();

        return text.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("REPLACE", StringComparison.OrdinalIgnoreCase);
    }
}
