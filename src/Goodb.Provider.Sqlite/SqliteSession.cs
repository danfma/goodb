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
    private bool _inTransaction;
    private int _transactionCalls;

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

            await new LockWait(connection)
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
            return;
        }

        EnterTransactionCall();

        try
        {
            ThrowIfRolledBackBySqlite();

            await new LockWait(connection)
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
        if (CommitsOnItsOwn(statement))
        {
            return await CommitWhenFreeAsync(
                    () => CountAsync(statement, cancellationToken),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        ThrowIfInTransactionCall();

        return await CountAsync(statement, cancellationToken).ConfigureAwait(false);
    }

    // A read is handed to the driver as it is, with no iterator of its own around it.
    public IAsyncEnumerable<TRow> QueryAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    ) =>
        IsWrite(statement.Sql)
            ? WriteAsync(statement, materialize, cancellationToken)
            : StreamAsync(statement, materialize, isOwnWrite: false, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        try
        {
            // The transaction of a write that is still waiting counts too: closing the connection would hand it to
            // the pool with its lock.
            EndTransaction();
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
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
        if (
            _inTransaction
            && connection.State == ConnectionState.Open
            && raw.sqlite3_get_autocommit(connection.Handle) != 0
        )
        {
            throw new InvalidOperationException(
                "SQLite rolled the transaction back after an error. Roll it back and run the whole unit of work again."
            );
        }
    }

    // SQLite would commit a write outside a transaction when its statement ends, and a statement with RETURNING
    // ends when it is reset, where nothing waits for the readers. So the write gets a transaction of its own.
    private bool CommitsOnItsOwn(PreparedStatement statement) =>
        !_inTransaction && IsWrite(statement.Sql);

    private async ValueTask<TResult> CommitWhenFreeAsync<TResult>(
        Func<ValueTask<TResult>> write,
        CancellationToken cancellationToken
    )
    {
        EnterTransactionCall();

        try
        {
            var wait = new LockWait(connection);
            await wait.ExecuteAsync("BEGIN IMMEDIATE", cancellationToken).ConfigureAwait(false);

            try
            {
                var result = await write().ConfigureAwait(false);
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
        if (Interlocked.CompareExchange(ref _transactionCalls, 1, 0) != 0)
        {
            throw SecondCall();
        }
    }

    private void LeaveTransactionCall() => Volatile.Write(ref _transactionCalls, 0);

    private void ThrowIfInTransactionCall()
    {
        if (Volatile.Read(ref _transactionCalls) != 0)
        {
            throw SecondCall();
        }
    }

    // Some errors end the transaction by themselves. The result is not looked at: the error that brought us here
    // is the one the caller has to see.
    private void RollBackUnlessSqliteDid()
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

    private async ValueTask<int> CountAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken
    )
    {
        await using var command = CreateCommand(statement);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    // Outside a transaction the rows of a write are all read before it commits, and given only after it did. Which
    // of the two it is, is decided here: when the enumeration starts, not when the query was created.
    private async IAsyncEnumerable<TRow> WriteAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        var rows = StreamAsync(
            statement,
            materialize,
            isOwnWrite: !_inTransaction,
            cancellationToken
        );

        if (_inTransaction)
        {
            await foreach (var row in rows.ConfigureAwait(false))
            {
                yield return row;
            }

            yield break;
        }

        var written = await CommitWhenFreeAsync(() => ReadAllAsync(rows), cancellationToken)
            .ConfigureAwait(false);

        foreach (var row in written)
        {
            yield return row;
        }
    }

    private async IAsyncEnumerable<TRow> StreamAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        bool isOwnWrite,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        // The write of a transaction of its own is the call that the others are refused for.
        if (!isOwnWrite)
        {
            ThrowIfInTransactionCall();
        }

        await using var command = CreateCommand(statement);
        await using var reader = (SqliteDataReader)
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var fieldReader = new SqliteFieldReader(reader);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return materialize(fieldReader);
        }
    }

    private SqliteCommand CreateCommand(PreparedStatement statement)
    {
        ThrowIfRolledBackBySqlite();
        var command = connection.CreateCommand();
        command.CommandText = statement.Sql;
        statement.BindParameters?.Invoke(new SqliteParameterWriter(command.Parameters));
        return command;
    }

    private static InvalidOperationException SecondCall() =>
        new(
            "The session is in the middle of a call that writes, begins or commits. A session runs one call at a "
                + "time; open another session for a second one."
        );

    private static async ValueTask<List<TRow>> ReadAllAsync<TRow>(IAsyncEnumerable<TRow> rows)
    {
        var all = new List<TRow>();

        await foreach (var row in rows.ConfigureAwait(false))
        {
            all.Add(row);
        }

        return all;
    }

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
