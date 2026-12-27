using System.Collections.Generic;
using System.Data;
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
    private CurrentReading _reading;

    public DialectId Dialect => DialectId.PostgreSql;

    public bool HoldsPolicies => true;

    public bool InCallersTransaction => callers?.Transaction is not null;

    private bool ConnectionFell => connection.State != ConnectionState.Open;

    // Npgsql runs every command in the transaction that the connection has; the property only has to agree.
    private NpgsqlTransaction? Transaction => callers?.Transaction ?? _unit?.Transaction;

    // BEGIN travels with the next statement, so this call has ended before anyone could dispose the session. The one
    // that still runs on a disposed session is another, and nothing must begin beside it.
    public async ValueTask BeginAsync(CancellationToken cancellationToken = default)
    {
        _running.ThrowIfDisposed();
        callers?.ThrowIfUnusable(isReading: _reading.IsRunning);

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
            callers?.ThrowIfUnusable(isReading: _reading.IsRunning);
            var gate = await CheckPoliciesAsync(statement, cancellationToken).ConfigureAwait(false);

            if (settings.Count == 0 && gate is null)
            {
                await using var command = CreateCommand(statement);

                return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var batch = CreateBatch(statement, gate, out var own);

            try
            {
                await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException x) when (gate?.RefusalOf(x) is { } refusal)
            {
                await gate.UndoAsync(connection, Transaction).ConfigureAwait(false);
                throw refusal;
            }

            // The rows of the statement alone: what stands before it reads rows of its own.
            return (int)own.RecordsAffected;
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
            callers?.ThrowIfUnusable(isReading: _reading.IsRunning);
            var gate = await CheckPoliciesAsync(statement, cancellationToken).ConfigureAwait(false);

            var isAlone = settings.Count == 0 && gate is null;

            // One of the two: a batch when settings or the question of the role have to go with the statement.
            await using var command = isAlone ? CreateCommand(statement) : null;
            await using var batch = isAlone ? null : CreateBatch(statement, gate, out _);

            var reader = await OpenReaderAsync(command, batch, gate, cancellationToken)
                .ConfigureAwait(false);

            var reading = _reading.Start(reader);

            try
            {
                await SkipToRowsAsync(reader, gate, cancellationToken).ConfigureAwait(false);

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

                    if (!IsStillAt(reading))
                    {
                        throw new InvalidOperationException(
                            "The transaction ended while its rows were read. Read them all before it ends."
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

                if (owns && _reading.Is(reading))
                {
                    var isOurs = IsStillAt(reading);
                    _reading.Take();

                    if (isOurs)
                    {
                        await reader.DisposeAsync().ConfigureAwait(false);
                    }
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

    // A transaction of the application may have ended without this session being asked.
    private bool IsStillAt(int reading) =>
        _reading.Is(reading) && callers is not { HasEnded: true };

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
            await EndTransactionAsync().ConfigureAwait(false);
            await EndReadingAsync().ConfigureAwait(false);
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
    // enumeration, paused when the session or its unit ended, never asks for. Once the application ended its transaction,
    // the driver has ended the reader too, and what it is at now is not of the session.
    private async ValueTask EndReadingAsync()
    {
        var reader = _reading.Take();

        if (reader is null || callers is null or { HasEnded: true })
        {
            return;
        }

        await reader.DisposeAsync().ConfigureAwait(false);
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

        // The rows that nobody asked for may hold the failure of the statement, which does not keep the unit from being
        // undone.
        await IgnoreFailureAsync(EndReadingAsync()).ConfigureAwait(false);

        // A transaction of a connection that the application closed is gone with it.
        if (callers is { IsOpen: false })
        {
            return;
        }

        try
        {
            await unit.DisposeAsync().ConfigureAwait(false);
        }
        // Whatever keeps a unit of a transaction of the application from being undone, a commit of the application would
        // keep its work. So its transaction ends here, with the connection.
        catch (Exception exception) when (callers is not null)
        {
            await callers.CloseOverUnitAsync(exception).ConfigureAwait(false);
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
    // too, and no state is left that a cancelled or failed call could get wrong. The question of the role goes the same
    // way (065).
    private NpgsqlBatch CreateBatch(
        PreparedStatement statement,
        RoleGate? gate,
        out NpgsqlBatchCommand own
    )
    {
        var batch = connection.CreateBatch();
        batch.Transaction = Transaction;
        gate?.AddBefore(batch);

        if (settings.Count > 0)
        {
            var values = new NpgsqlBatchCommand(SettingsSql());

            foreach (var setting in settings)
            {
                values.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Name });
                values.Parameters.Add(new NpgsqlParameter<string> { TypedValue = setting.Value });
            }

            batch.BatchCommands.Add(values);
        }

        gate?.AddQuestion(batch);

        own = new NpgsqlBatchCommand(statement.Sql);
        statement.BindParameters?.Invoke(new PostgreSqlParameterWriter(own.Parameters));

        batch.BatchCommands.Add(own);
        gate?.AddAfter(batch);

        if (WaitsWithoutLimit(statement))
        {
            batch.Timeout = 0;
        }

        return batch;
    }

    private ValueTask<NpgsqlDataReader> OpenReaderAsync(
        NpgsqlCommand? command,
        NpgsqlBatch? batch,
        RoleGate? gate,
        CancellationToken cancellationToken
    ) =>
        RefusingAsync(
            gate,
            () =>
                NamingMismatchAsync(
                    (command, batch),
                    static (x, token) =>
                        x.command?.ExecuteReaderAsync(token) ?? x.batch!.ExecuteReaderAsync(token),
                    cancellationToken
                )
        );

    // Past what set_config and the question of the role return in a batch.
    private async ValueTask SkipToRowsAsync(
        NpgsqlDataReader reader,
        RoleGate? gate,
        CancellationToken cancellationToken
    )
    {
        var before = (settings.Count == 0 ? 0 : 1) + (gate is null ? 0 : RoleGate.Results);

        for (var i = 0; i < before; i++)
        {
            await RefusingAsync(
                    gate,
                    () =>
                        NamingMismatchAsync(
                            reader,
                            static (x, token) => x.NextResultAsync(token),
                            cancellationToken
                        ),
                    reader
                )
                .ConfigureAwait(false);
        }
    }

    // A refusal of the role (065) puts the transaction back, for which the reader has to be out of the way.
    private async ValueTask<TAnswer> RefusingAsync<TAnswer>(
        RoleGate? gate,
        Func<ValueTask<TAnswer>> ask,
        NpgsqlDataReader? reader = null
    )
    {
        try
        {
            return await ask().ConfigureAwait(false);
        }
        catch (PostgresException x) when (gate?.RefusalOf(x) is { } refusal)
        {
            if (reader is not null)
            {
                await reader.DisposeAsync().ConfigureAwait(false);
            }

            await gate.UndoAsync(connection, Transaction).ConfigureAwait(false);
            throw refusal;
        }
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

    // What the database is asked before a statement over a table with a policy, and what has to be asked with it.
    private async ValueTask<RoleGate?> CheckPoliciesAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken
    )
    {
        if (statement.PolicedTables.Count == 0)
        {
            return null;
        }

        var left = LeftToRole(statement);

        await policies
            .EnsureHeldAsync(connection, Transaction, statement.PolicedTables, cancellationToken)
            .ConfigureAwait(false);

        // A transaction of the application has to outlive a refusal. One of Goodb is not committed after it.
        return left.Count == 0 ? null : new RoleGate(left, callers?.Transaction is not null);
    }

    // Those that the session of Goodb said it holds no values of, or, for a session without any that is used
    // directly, every one of them.
    private IReadOnlyList<TableLeftToRole> LeftToRole(PreparedStatement statement)
    {
        if (statement.TablesLeftToRole.Count > 0 || settings.Count > 0)
        {
            return statement.TablesLeftToRole;
        }

        ThrowIfNoRoleGoesWithoutValues(statement.PolicedTables);

        return [.. statement.PolicedTables.Select(x => new TableLeftToRole(x, RefusalWithout(x)))];
    }

    private static void ThrowIfNoRoleGoesWithoutValues(IReadOnlyList<PolicedTable> tables)
    {
        if (tables.FirstOrDefault(x => !x.RolesWithoutValues.Any()) is { } held)
        {
            throw new InvalidOperationException(RefusalWithout(held));
        }
    }

    private static string RefusalWithout(PolicedTable table) =>
        $"'{table.Entity}' has a policy, and the session holds no values: open it with "
        + "OpenSessionAsync(values).";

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
}
