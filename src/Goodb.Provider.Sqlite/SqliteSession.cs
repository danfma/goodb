using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.Sqlite.Io;
using Goodb.Provider.Sqlite.Locking;
using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite;

/// <summary>An <see cref="IDbSession"/> over a <see cref="SqliteConnection"/> and what it began on it, if anything.
/// Its transaction is not one of the driver, whose BEGIN and COMMIT block the thread while they wait.</summary>
/// <param name="connection">The connection.</param>
/// <param name="callers">Given when the connection is of the application, and stays open.</param>
internal sealed class SqliteSession(SqliteConnection connection, CallersConnection? callers = null)
    : IDbSession
{
    private readonly GuardedConnection _connection = new(connection, callers);
    private readonly SessionWriteTurn _writeTurn = new(typeof(SqliteSession));

    private bool _inTransaction;
    private bool _turnedWritesOff;
    private int _exclusiveCallRunning;

    public DialectId Dialect => DialectId.Sqlite;

    public bool HoldsPolicies => false;

    public bool InCallersTransaction => _connection.InCallersTransaction;

    // Each statement commits on its own, unless a transaction was begun around them.
    public bool CommitsBatchAsOne => false;

    // Immediate, not deferred: the write lock is taken at the start, where it can be waited for. Two deferred
    // transactions that read and then write block each other in a way no wait solves.
    public async ValueTask BeginAsync(CancellationToken cancellationToken = default)
    {
        EnterExclusiveCall();

        try
        {
            ThrowIfUnusable();

            ThrowIfInTransaction();

            var wait = new LockWait(_connection);
            await wait.AcquireTurnAsync(_writeTurn, cancellationToken).ConfigureAwait(false);

            try
            {
                await wait.ExecuteAsync(UnitStep.Begin, cancellationToken).ConfigureAwait(false);

                using (_connection.Hold())
                {
                    _inTransaction = true;
                }
            }
            catch
            {
                _writeTurn.Release();
                throw;
            }
        }
        finally
        {
            LeaveExclusiveCall();
        }
    }

    // Each of the three levels is met by a transaction of SQLite, which is serializable.
    public async ValueTask BeginAsync(
        SessionTransactionOptions options,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(options);

        if (InCallersTransaction)
        {
            throw new InvalidOperationException(
                "The session is in a transaction of the application, where it begins a savepoint, which takes no options."
            );
        }

        if (!options.IsReadOnly)
        {
            await BeginAsync(cancellationToken).ConfigureAwait(false);

            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        BeginReading();
    }

    public ValueTask<IDbCheckpoint> SetCheckpointAsync(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfExclusiveCallRunning();
        ThrowIfUnusable();

        if (!_inTransaction)
        {
            throw new InvalidOperationException("The session has begun no transaction.");
        }

        ThrowIfRolledBackBySqlite();

        IDbCheckpoint checkpoint = new SqliteCheckpoint(this, _connection.SetCheckpoint());

        return ValueTask.FromResult(checkpoint);
    }

    // What is refused is told by the task, so that whoever observes the call sees it.
    internal ValueTask ReleaseAsync(UnitSql checkpoint, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfExclusiveCallRunning();
            ThrowIfUnusable();
            ThrowIfRolledBackBySqlite();
            _connection.ReleaseCheckpoint(checkpoint);

            return ValueTask.CompletedTask;
        }
        catch (Exception exception)
        {
            return ValueTask.FromException(exception);
        }
    }

    // Nothing to do without what the savepoint was set in: that was rolled back with it.
    internal ValueTask RollbackToAsync(UnitSql checkpoint)
    {
        if (!_inTransaction)
        {
            return ValueTask.CompletedTask;
        }

        if (_connection.RollBackTo(checkpoint) is { } lost)
        {
            ReleaseWriteTurnIfRolledBack();

            return ValueTask.FromException(lost);
        }

        return ValueTask.CompletedTask;
    }

    internal (SqliteCommand Command, SqliteDataReader Reader) StartStreaming(
        SqlStatement statement,
        CancellationToken cancellationToken
    )
    {
        var joinsTransaction = _inTransaction;
        ThrowIfExclusiveCallRunning();
        ThrowIfUnusable();

        using var held = _connection.Hold();
        ThrowIfRolledBackBySqlite();
        var command = _connection.CreateCommand(statement);

        try
        {
            ThrowIfNotItsTurn(joinsTransaction);

            // A statement with RETURNING writes every row at its first step, where a mismatch then shows.
            var reader = _connection.StartReading(command, cancellationToken);

            return (command, reader);
        }
        catch (SqliteException x) when (SqliteFailure.Translate(x) is { } translated)
        {
            command.Dispose();
            throw translated;
        }
        catch
        {
            command.Dispose();
            throw;
        }
        finally
        {
            ReleaseWriteTurnIfRolledBack();
        }
    }

    internal bool ReadNext<TRow>(
        SqliteDataReader reader,
        SqliteFieldReader fieldReader,
        RowMaterializer<TRow> materialize,
        out TRow row,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return _connection.ReadNext(
                reader,
                fieldReader,
                materialize,
                out row,
                cancellationToken
            );
        }
        catch (SqliteException x) when (SqliteFailure.Translate(x) is { } translated)
        {
            throw translated;
        }
        finally
        {
            ReleaseWriteTurnIfRolledBack();
        }
    }

    internal void FinishStreaming(SqliteDataReader reader, SqliteCommand command) =>
        _connection.FinishReading(reader, command);

    // BEGIN IMMEDIATE already lets one transaction write at a time.
    public ValueTask LockSchemaAsync(CancellationToken cancellationToken = default) => default;

    public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        if (!_inTransaction)
        {
            // A begin or a write that has not ended leaves nothing to commit yet: this is a second call.
            ThrowIfExclusiveCallRunning();

            // A commit that ends without an error says that something was kept.
            _connection.ThrowIfClosed();

            return;
        }

        EnterExclusiveCall();

        try
        {
            ThrowIfUnusable();
            ThrowIfRolledBackBySqlite();

            await new LockWait(_connection)
                .ExecuteAsync(UnitStep.Commit, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqliteException exception) when (!_inTransaction)
        {
            throw new InvalidOperationException(
                "The transaction was rolled back while its commit was waiting.",
                exception
            );
        }
        catch
        {
            // In place of the failure of the commit, which does not say that the transaction is gone.
            if (EndTransaction() is { } lost)
            {
                throw lost;
            }

            throw;
        }
        finally
        {
            EndTransaction();
            LeaveExclusiveCall();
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

        if (EndTransaction() is { } lost)
        {
            return ValueTask.FromException(lost);
        }

        return cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled(cancellationToken)
            : ValueTask.CompletedTask;
    }

    public ValueTask<int> ExecuteAsync(
        AdmittedStatement statement,
        CancellationToken cancellationToken = default
    ) =>
        RunAsync(
            statement.Prepared,
            static (session, prepared, token) => session.Count(prepared, token),
            cancellationToken
        );

    // SQLite is in the process: there is no round trip to spare.
    public ValueTask ExecuteBatchAsync(
        IReadOnlyList<BatchedStatement> statements,
        CancellationToken cancellationToken = default
    ) => StatementsInTurn.ExecuteAsync(this, statements, cancellationToken);

    // A read streams through SqliteRowStream, taking the connection lock only for each step.
    public IAsyncEnumerable<TRow> QueryAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    ) =>
        IsWrite(statement.Prepared.Sql)
            ? WriteAsync(statement.Prepared, materialize, cancellationToken)
            : StreamAsync(statement.Prepared, materialize, cancellationToken);

    // Reads every row synchronously inside the connection lock without boxing or copying (081).
    public ValueTask<IReadOnlyList<TRow>> QueryListAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    ) =>
        RunAsync(
            statement.Prepared,
            materialize,
            static (session, prepared, read, token) => session.ReadAll(prepared, read, token),
            cancellationToken
        );

    public ValueTask DisposeAsync()
    {
        // The transaction of a write that is still waiting counts too: closing the connection would hand it to the
        // pool with its lock. Release the write turn only after the connection has rolled back and closed.
        try
        {
            return _connection.Close(ref _inTransaction, ref _turnedWritesOff) is { } lost
                ? ValueTask.FromException(lost)
                : ValueTask.CompletedTask;
        }
        finally
        {
            _writeTurn.Close();
        }
    }

    // It waits for no lock: the first read does.
    private void BeginReading()
    {
        EnterExclusiveCall();

        try
        {
            ThrowIfUnusable();
            ThrowIfInTransaction();

            using (_connection.Hold())
            {
                _connection.BeginReading(ref _turnedWritesOff);
                _inTransaction = true;
            }
        }
        finally
        {
            LeaveExclusiveCall();
        }
    }

    private void ThrowIfInTransaction()
    {
        if (_inTransaction)
        {
            throw new InvalidOperationException(
                "The session is already in a transaction. Commit or roll it back before beginning another."
            );
        }
    }

    private InvalidOperationException? EndTransaction()
    {
        _inTransaction = false;

        try
        {
            return _connection.RollBack();
        }
        finally
        {
            _connection.AllowWrites(ref _turnedWritesOff);
            _writeTurn.Release();
        }
    }

    private void ReleaseWriteTurnIfRolledBack()
    {
        if (_inTransaction && (_connection.IsClosed || _connection.IsOpenWithoutTransaction))
        {
            _writeTurn.Release();
        }
    }

    // Some errors, and a conflict clause of ROLLBACK, end the transaction by themselves. A statement run after that
    // would commit on its own. The flag is read again after SQLite answered: a rollback clears it before it ends the
    // transaction of SQLite, so one that comes in between is not taken for this. The first read spares that question.
    private void ThrowIfRolledBackBySqlite()
    {
        if (_inTransaction && _connection.IsOpenWithoutTransaction && _inTransaction)
        {
            _connection.ForgetRolledBackUnit();
            _writeTurn.Release();

            throw new InvalidOperationException(
                "SQLite rolled the transaction back after an error. Roll it back and run the whole unit of work "
                    + "again."
            );
        }
    }

    // SQLite would commit a write outside a transaction when its statement ends, and a statement with RETURNING
    // ends when it is reset, where nothing waits for the readers. So the write gets a transaction of its own.
    private bool CommitsOnItsOwn(SqlStatement statement) =>
        !_inTransaction && !InCallersTransaction && IsWrite(statement.Sql);

    // A session that was disposed says that first.
    private void ThrowIfUnusable()
    {
        ThrowIfReleased();
        _connection.ThrowIfUnusable();
    }

    private void ThrowIfReleased() => ObjectDisposedException.ThrowIf(_connection.IsReleased, this);

    private ValueTask<TResult> RunAsync<TResult>(
        SqlStatement prepared,
        Func<SqliteSession, SqlStatement, CancellationToken, TResult> run,
        CancellationToken cancellationToken
    ) =>
        RunAsync(
            prepared,
            run,
            static (session, statement, action, token) => action(session, statement, token),
            cancellationToken
        );

    private async ValueTask<TResult> RunAsync<TArg, TResult>(
        SqlStatement prepared,
        TArg arg,
        Func<SqliteSession, SqlStatement, TArg, CancellationToken, TResult> run,
        CancellationToken cancellationToken
    )
    {
        var joinsTransaction = _inTransaction;

        if (CommitsOnItsOwn(prepared))
        {
            return await CommitWhenFreeAsync(
                    () => run(this, prepared, arg, cancellationToken),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        // Said first: a call that writes leaves the connection in a transaction that would be taken for another one.
        if (_connection.IsCallers)
        {
            ThrowIfExclusiveCallRunning();
        }

        ThrowIfUnusable();

        using (_connection.Hold())
        {
            ThrowIfNotItsTurn(joinsTransaction);

            return run(this, prepared, arg, cancellationToken);
        }
    }

    private async ValueTask<TResult> CommitWhenFreeAsync<TResult>(
        Func<TResult> write,
        CancellationToken cancellationToken
    )
    {
        EnterExclusiveCall();

        try
        {
            ThrowIfUnusable();

            if (_inTransaction)
            {
                throw new InvalidOperationException(
                    "The transaction of the session changed before the statement could run. A session runs one call at "
                        + "a time."
                );
            }

            var wait = new LockWait(_connection);
            await wait.AcquireTurnAsync(_writeTurn, cancellationToken).ConfigureAwait(false);

            try
            {
                await wait.ExecuteAsync(UnitStep.Begin, cancellationToken).ConfigureAwait(false);

                try
                {
                    var result = write();

                    await wait.ExecuteAsync(UnitStep.Commit, cancellationToken)
                        .ConfigureAwait(false);

                    return result;
                }
                catch
                {
                    _connection.RollBack();
                    throw;
                }
            }
            finally
            {
                _writeTurn.Release();
            }
        }
        finally
        {
            LeaveExclusiveCall();
        }
    }

    // A call that begins or commits a transaction, or writes in one of its own, is exclusive: another one would run
    // inside that transaction, and report a success that it may still take back.
    private void EnterExclusiveCall()
    {
        if (Interlocked.CompareExchange(ref _exclusiveCallRunning, 1, 0) != 0)
        {
            throw SecondCall();
        }
    }

    private void LeaveExclusiveCall() => Volatile.Write(ref _exclusiveCallRunning, 0);

    private void ThrowIfExclusiveCallRunning()
    {
        if (Volatile.Read(ref _exclusiveCallRunning) != 0)
        {
            throw SecondCall();
        }
    }

    private int Count(SqlStatement statement, CancellationToken cancellationToken)
    {
        using var held = _connection.Hold();
        ThrowIfRolledBackBySqlite();

        try
        {
            return _connection.Count(statement, cancellationToken);
        }
        catch (SqliteException x) when (SqliteFailure.Translate(x) is { } translated)
        {
            throw translated;
        }
        finally
        {
            ReleaseWriteTurnIfRolledBack();
        }
    }

    private IReadOnlyList<TRow> ReadAll<TRow>(
        SqlStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    )
    {
        using var held = _connection.Hold();
        ThrowIfRolledBackBySqlite();

        try
        {
            return _connection.ReadAll(statement, materialize, cancellationToken);
        }
        catch (SqliteException x) when (SqliteFailure.Translate(x) is { } translated)
        {
            throw translated;
        }
        finally
        {
            ReleaseWriteTurnIfRolledBack();
        }
    }

    // Outside a transaction the rows of a write are all read before it commits, and given only after it did. Which
    // of the two it is, is decided here: when the enumeration starts, not when the query was created.
    private async IAsyncEnumerable<TRow> WriteAsync<TRow>(
        SqlStatement statement,
        RowMaterializer<TRow> materialize,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        if (_inTransaction || InCallersTransaction)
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

    private SqliteRowStream<TRow> StreamAsync<TRow>(
        SqlStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    ) => new(this, statement, materialize, cancellationToken);

    // Asked while the connection is held for the statement: another thread may have begun or ended a transaction
    // since the call came, and the statement would run on the wrong side of it. Holding it has refused a disposed
    // session first, which ended its transaction too, and that is what the caller has to hear.
    private void ThrowIfNotItsTurn(bool joinsTransaction)
    {
        ThrowIfExclusiveCallRunning();

        if (joinsTransaction != _inTransaction)
        {
            throw new InvalidOperationException(
                "The transaction of the session changed before the statement could run. A session runs one call at "
                    + "a time."
            );
        }
    }

    // The call that runs may be one that was waiting when the session was disposed and has not heard of it yet.
    private InvalidOperationException SecondCall() =>
        _connection.IsClosed
            ? new ObjectDisposedException(nameof(SqliteSession))
            : new InvalidOperationException(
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
