using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.PostgreSql;
using Goodb.Provider.PostgreSql.Io;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>An <see cref="IDbSession"/> over an <see cref="NpgsqlConnection"/> and what it began on it, if anything.</summary>
/// <param name="connection">The connection.</param>
/// <param name="namesTimeLimit">Whether the connection string says how long a statement may take.</param>
/// <param name="settings">The session values, sent with each statement.</param>
/// <param name="policies">The check of the policies of the database.</param>
/// <param name="callers">Given when the connection is of the application, and stays open.</param>
internal sealed class PostgreSqlSession(
    NpgsqlConnection connection,
    bool namesTimeLimit,
    IReadOnlyList<SessionSetting> settings,
    PolicyCheck policies,
    CallersConnection? callers = null
) : IDbSession
{
    private const string SchemaLock = "SELECT pg_advisory_xact_lock(" + SchemaLockKey.Value + ")";

    private RunningCall _running;

    private IPostgreSqlUnit? _unit;
    private NpgsqlDataReader? _reader;

    // A savepoint that was left while the connection took no rollback: its work is not to stay.
    private IPostgreSqlUnit? _notUndone;

    public DialectId Dialect => DialectId.PostgreSql;

    public bool HoldsPolicies => true;

    private bool ConnectionFell => connection.State != ConnectionState.Open;

    // Npgsql runs every command in the transaction that the connection has; the property only has to agree.
    private NpgsqlTransaction? Transaction => callers?.Transaction ?? _unit?.Transaction;

    // BEGIN travels with the next statement, so this call has ended before anyone could dispose the session. The one
    // that still runs on a disposed session is another, and nothing must begin beside it.
    public async ValueTask BeginAsync(CancellationToken cancellationToken = default)
    {
        _running.ThrowIfDisposed();
        await PrepareAsync(cancellationToken).ConfigureAwait(false);

        _unit = callers is { Transaction: { } theirs }
            ? await Savepoint.SetAsync(callers, theirs, cancellationToken).ConfigureAwait(false)
            : new OwnTransaction(
                await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            );
    }

    public async ValueTask LockSchemaAsync(CancellationToken cancellationToken = default)
    {
        var owns = _running.Enter();

        try
        {
            await using var command = CreateCommand(new PreparedStatement(SchemaLock));

            // The one that holds it may take longer than a statement is given: only the token ends the wait.
            command.CommandTimeout = 0;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        if (_unit is not { } unit)
        {
            // A commit that ends without an error says that something was kept.
            _running.ThrowIfDisposed();

            return;
        }

        var owns = _running.EnterCommit();

        try
        {
            // Thrown with the transaction kept, so that the next commit says the same until a rollback ends it.
            ThrowIfConnectionFell();

            try
            {
                await unit.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await DiscardTransactionAsync(owns).ConfigureAwait(false);
            }
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    public async ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        if (_unit is not { } unit)
        {
            return;
        }

        // The driver refuses a rollback while a commit waits. That commit goes on, so the transaction is still the
        // one of this session: dropping it would not undo it. Asked before the call, for the commit may end before the
        // filter below runs.
        var commitIsWaiting = _running.IsCommit;
        var owns = _running.Enter();

        try
        {
            // A connection that fell under an earlier call has been rolled back by the server, and its transaction
            // disposed by the driver: asked to roll it back, it would answer with that in place of the first failure.
            if (!commitIsWaiting && ConnectionFell)
            {
                await DiscardTransactionAsync(owns).ConfigureAwait(false);

                return;
            }

            try
            {
                await unit.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }
            catch when (!commitIsWaiting)
            {
                await DiscardTransactionAsync(owns).ConfigureAwait(false);
                throw;
            }

            await DiscardTransactionAsync(owns).ConfigureAwait(false);
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    public async ValueTask<int> ExecuteAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken = default
    )
    {
        var owns = _running.Enter();

        try
        {
            await PrepareAsync(cancellationToken).ConfigureAwait(false);
            await CheckPoliciesAsync(statement, cancellationToken).ConfigureAwait(false);

            if (settings.Count == 0)
            {
                await using var command = CreateCommand(statement);

                return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var batch = CreateBatch(statement);
            await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            // The rows of the statement alone: the settings before it read one.
            return (int)batch.BatchCommands[1].RecordsAffected;
        }
        catch (PostgresException x) when (SharedPartMismatch.Of(x) is { } mismatch)
        {
            throw mismatch;
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    // A call runs from one row asked for to the next, not while the caller holds a row: the first one includes the
    // start of the statement, the last one what the driver still reads when the reader is disposed.
    public async IAsyncEnumerable<TRow> QueryAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var owns = _running.Enter();

        try
        {
            await PrepareAsync(cancellationToken).ConfigureAwait(false);
            await CheckPoliciesAsync(statement, cancellationToken).ConfigureAwait(false);

            // One of the two: a batch when settings have to go with the statement.
            await using var command = settings.Count == 0 ? CreateCommand(statement) : null;
            await using var batch = settings.Count == 0 ? null : CreateBatch(statement);

            var reader = await NamingMismatchAsync(
                    (command, batch),
                    static (x, token) =>
                        x.command?.ExecuteReaderAsync(token) ?? x.batch!.ExecuteReaderAsync(token),
                    cancellationToken
                )
                .ConfigureAwait(false);

            _reader = reader;

            try
            {
                if (batch is not null)
                {
                    // Past what set_config returns.
                    await NamingMismatchAsync(
                            reader,
                            static (x, token) => x.NextResultAsync(token),
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                }

                var fieldReader = new PostgreSqlFieldReader(reader);

                while (
                    await NamingMismatchAsync(
                            reader,
                            static (x, token) => x.ReadAsync(token),
                            cancellationToken
                        )
                        .ConfigureAwait(false)
                )
                {
                    var row = materialize(fieldReader);
                    await LeaveAsync(owns).ConfigureAwait(false);
                    owns = false;

                    yield return row;

                    owns = _running.Enter();

                    // Another call runs, and it may be a rollback or a close that is at this very reader.
                    if (!owns)
                    {
                        throw new InvalidOperationException(
                            "Another call of the session is running. A session runs one call at a time."
                        );
                    }
                }
            }
            finally
            {
                // The driver reads what is left of the answer here, which a caller that stops early marks as a call
                // too. Without the mark, another call or the close deals with the reader, and may still be at it: two
                // on one reader would leave the connection stuck.
                owns = owns || _running.TryEnter();

                if (owns)
                {
                    _reader = null;
                    await reader.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    // While a call runs, neither throws nor waits: that call closes the connection when it ends. Nothing is
    // cancelled, so a statement outside a transaction is committed as it would have been.
    public async ValueTask DisposeAsync()
    {
        if (_running.Close())
        {
            await CloseAsync().ConfigureAwait(false);
        }
    }

    private async ValueTask LeaveAsync(bool owns)
    {
        if (!owns)
        {
            return;
        }

        while (true)
        {
            switch (_running.Leave())
            {
                case RunningCall.LeftToDo.RollBack:
                    await IgnoreFailureAsync(EndTransactionAsync()).ConfigureAwait(false);
                    break;

                case RunningCall.LeftToDo.Close:
                    await IgnoreFailureAsync(CloseAsync()).ConfigureAwait(false);
                    return;

                default:
                    return;
            }
        }
    }

    // A commit that was sent, or a rollback, ends the transaction, also when the driver refused it because another
    // call runs. Then that call ends it, for the driver cannot until it has ended.
    private async ValueTask DiscardTransactionAsync(bool owns)
    {
        if (owns)
        {
            await EndTransactionAsync().ConfigureAwait(false);
        }
        else if (_running.TakeRollback())
        {
            try
            {
                await EndTransactionAsync().ConfigureAwait(false);
            }
            finally
            {
                await LeaveAsync(owns: true).ConfigureAwait(false);
            }
        }
    }

    // The server rolls back what a fallen connection had open, and the driver disposes the transaction: asked to commit
    // it, the driver would answer with that, which no one who catches a DbException sees.
    private void ThrowIfConnectionFell()
    {
        if (ConnectionFell)
        {
            throw new LostTransactionException();
        }
    }

    private async ValueTask CloseAsync()
    {
        try
        {
            await DisposeReaderAsync().ConfigureAwait(false);
            await EndTransactionAsync().ConfigureAwait(false);
            await UndoAsync().ConfigureAwait(false);
        }
        finally
        {
            if (callers is null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    // Closing its own connection takes the reader with it. One of the application would stay busy with the rows that an
    // enumeration, paused when the session or its unit ended, never asks for.
    private async ValueTask DisposeReaderAsync()
    {
        if (callers is null || _reader is not { } reader)
        {
            return;
        }

        _reader = null;
        await reader.DisposeAsync().ConfigureAwait(false);
    }

    // The last chance for a savepoint that could not be rolled back when it was left.
    private async ValueTask UndoAsync()
    {
        if (_notUndone is not { } unit || callers is { IsOpen: false })
        {
            return;
        }

        _notUndone = null;

        try
        {
            await unit.DisposeAsync().ConfigureAwait(false);
        }
        catch (NpgsqlOperationInProgressException exception)
        {
            throw NotUndone("the connection is busy with a reader of the application", exception);
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            throw NotUndone("the rollback to its savepoint failed", exception);
        }
    }

    // The driver refuses a command that still points to a completed transaction, so the reference is dropped
    // before the disposal; disposing an active transaction rolls it back.
    private async ValueTask EndTransactionAsync()
    {
        if (_unit is not { } unit)
        {
            return;
        }

        _unit = null;

        // A transaction of a connection that the application closed is gone with it.
        if (callers is { IsOpen: false })
        {
            return;
        }

        await DisposeReaderAsync().ConfigureAwait(false);

        try
        {
            await unit.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
            when (callers is not null && exception is DbException or InvalidOperationException)
        {
            _notUndone = unit;
        }
    }

    // Asked of a connection of the application only, which may have been used since the last call. A statement sent
    // after a savepoint that was left would be undone with it later, so that one is rolled back first.
    private async ValueTask PrepareAsync(CancellationToken cancellationToken)
    {
        if (callers is null)
        {
            return;
        }

        callers.ThrowIfUnusable(isReading: _reader is not null);

        if (_notUndone is { } unit)
        {
            await unit.RollbackAsync(cancellationToken).ConfigureAwait(false);
            _notUndone = null;
        }
    }

    private NpgsqlCommand CreateCommand(PreparedStatement statement)
    {
        var command = connection.CreateCommand();
        command.CommandText = statement.Sql;
        command.Transaction = Transaction;
        statement.BindParameters?.Invoke(new PostgreSqlParameterWriter(command.Parameters));

        if (WaitsWithoutLimit(statement))
        {
            command.CommandTimeout = 0;
        }

        return command;
    }

    // A statement that returns rows may fail when it is sent, when its result is reached after that of the settings, or
    // at a later row.
    private static async ValueTask<TAnswer> NamingMismatchAsync<TSource, TAnswer>(
        TSource source,
        Func<TSource, CancellationToken, Task<TAnswer>> ask,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await ask(source, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException x) when (SharedPartMismatch.Of(x) is { } mismatch)
        {
            throw mismatch;
        }
    }

    // The settings and the statement go in one round trip, and in one transaction: the explicit one, or that which the
    // batch is by itself, which lasts until its rows have been read. So the values end with it, on a pooled connection
    // too, and no state is left that a cancelled or failed call could get wrong.
    private NpgsqlBatch CreateBatch(PreparedStatement statement)
    {
        var batch = connection.CreateBatch();
        batch.Transaction = Transaction;

        var values = new NpgsqlBatchCommand(SettingsSql());

        foreach (var setting in settings)
        {
            values.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Name });
            values.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Value });
        }

        var command = new NpgsqlBatchCommand(statement.Sql);
        statement.BindParameters?.Invoke(new PostgreSqlParameterWriter(command.Parameters));

        batch.BatchCommands.Add(values);
        batch.BatchCommands.Add(command);

        if (WaitsWithoutLimit(statement))
        {
            batch.Timeout = 0;
        }

        return batch;
    }

    private bool WaitsWithoutLimit(PreparedStatement statement) =>
        statement.MayTakeLong && !namesTimeLimit;

    private string SettingsSql() =>
        "SELECT "
        + string.Join(
            ", ",
            Enumerable
                .Range(0, settings.Count)
                .Select(x => $"set_config(${(2 * x) + 1}, ${(2 * x) + 2}, true)")
        );

    private ValueTask CheckPoliciesAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken
    )
    {
        if (statement.PolicedTables.Count == 0)
        {
            return ValueTask.CompletedTask;
        }

        if (settings.Count == 0)
        {
            throw new InvalidOperationException(
                $"'{statement.PolicedTables[0].Entity}' has a policy, and the session holds no values: open it "
                    + "with OpenSessionAsync(values)."
            );
        }

        return policies.EnsureHeldAsync(
            connection,
            Transaction,
            statement.PolicedTables,
            cancellationToken
        );
    }

    // What a call was left to do is nobody's to answer for: the caller of that call has to see how its own work went,
    // a commit above all, not how the cleaning after it did.
    private static async ValueTask IgnoreFailureAsync(ValueTask cleaning)
    {
        try
        {
            await cleaning.ConfigureAwait(false);
        }
        catch (Exception) { }
    }

    private static InvalidOperationException NotUndone(string reason, Exception cause) =>
        new(
            $"The work of a unit could not be rolled back, for {reason}. Roll the transaction back: a commit could "
                + "keep that work.",
            cause
        );
}
