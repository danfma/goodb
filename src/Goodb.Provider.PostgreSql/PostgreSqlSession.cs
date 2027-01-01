using System.Collections.Generic;
using System.Data;
using System.Runtime.CompilerServices;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Policies;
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

    private const string ReadOnly = "SET TRANSACTION READ ONLY";

    private RunningCall _running;

    private IPostgreSqlUnit? _unit;
    private CurrentReading _reading;

    public DialectId Dialect => DialectId.PostgreSql;

    public bool HoldsPolicies => true;

    public bool InCallersTransaction => callers?.Transaction is not null;

    // Without error barriers, the server runs a batch as one implicit transaction.
    public bool CommitsBatchAsOne => true;

    private bool ConnectionFell => connection.State != ConnectionState.Open;

    // One of the application, or one that the session began on its connection. It outlives a refusal, which the questions of
    // a batch need a savepoint for.
    private bool IsInTransactionOfCallersConnection =>
        callers is not null && Transaction is not null;

    // Sent with each statement, or applied by the application and compared.
    private bool HoldsValues => settings.Count > 0 || callers is { Values: not null };

    // Npgsql runs every command in the transaction that the connection has; the property only has to agree.
    private NpgsqlTransaction? Transaction => callers?.Transaction ?? _unit?.Transaction;

    // BEGIN travels with the next statement, so this call has ended before anyone could dispose the session. The one
    // that still runs on a disposed session is another, and nothing must begin beside it.
    public async ValueTask BeginAsync(CancellationToken cancellationToken = default)
    {
        _running.ThrowIfDisposed();
        callers?.ThrowIfUnusable(isReading: _reading.IsRunning);

        _unit = callers is { Transaction: { } theirs }
            ? await Savepoint
                .SetAsync(callers, connection, theirs, cancellationToken)
                .ConfigureAwait(false)
            : new OwnTransaction(
                await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            );
    }

    // The level travels with BEGIN. What forbids writes has a round trip of its own, so the call is marked as running.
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

        var owns = _running.Enter();

        try
        {
            callers?.ThrowIfUnusable(isReading: _reading.IsRunning);

            _unit = new OwnTransaction(
                await BeginTransactionAsync(options.Isolation, cancellationToken)
                    .ConfigureAwait(false)
            );

            if (options.IsReadOnly)
            {
                await ForbidWritesAsync(owns, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    public async ValueTask<IDbCheckpoint> SetCheckpointAsync(
        CancellationToken cancellationToken = default
    )
    {
        var owns = _running.Enter();

        try
        {
            callers?.ThrowIfUnusable(isReading: _reading.IsRunning);

            if (_unit is not { } unit)
            {
                throw new InvalidOperationException("The session has begun no transaction.");
            }

            // SAVEPOINT travels with the next statement, as BEGIN does, so the token is not looked at until then.
            cancellationToken.ThrowIfCancellationRequested();

            var savepoint = await Savepoint
                .SetAsync(callers, connection, unit.Transaction, cancellationToken)
                .ConfigureAwait(false);

            return new PostgreSqlCheckpoint(this, savepoint);
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    internal async ValueTask ReleaseAsync(Savepoint savepoint, CancellationToken cancellationToken)
    {
        var owns = _running.Enter();

        try
        {
            ThrowIfConnectionFell();
            await savepoint.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    // Nothing to do without what the savepoint was set in: that was rolled back with it.
    internal async ValueTask RollbackToAsync(Savepoint savepoint)
    {
        if (_unit is null)
        {
            return;
        }

        var owns = _running.Enter();

        try
        {
            await savepoint.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        // As for a unit (051): what cannot be undone alone, a commit of the application would keep.
        catch (Exception exception) when (callers is not null)
        {
            await callers.CloseOverUnitAsync(exception).ConfigureAwait(false);
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    public async ValueTask LockSchemaAsync(CancellationToken cancellationToken = default)
    {
        var owns = _running.Enter();

        try
        {
            await using var command = CreateCommand(new SqlStatement(SchemaLock));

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
        AdmittedStatement statement,
        CancellationToken cancellationToken = default
    )
    {
        var owns = _running.Enter();

        try
        {
            callers?.ThrowIfUnusable(isReading: _reading.IsRunning);

            var questions = await CheckSessionAsync([statement], cancellationToken)
                .ConfigureAwait(false);

            if (settings.Count == 0 && questions is null)
            {
                await using var command = CreateCommand(statement.Prepared);

                try
                {
                    var rows = await command
                        .ExecuteNonQueryAsync(cancellationToken)
                        .ConfigureAwait(false);

                    return ChangedRows.Of(rows);
                }
                catch (PostgresException x)
                    when (PostgreSqlFailure.Translate(x, statement.Prepared) is { } translated)
                {
                    throw translated;
                }
            }

            await using var envelope = Envelope([statement], questions);

            try
            {
                return await envelope.ExecuteAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException x)
                when (PostgreSqlFailure.Translate(x, envelope.FailingStatement()) is { } translated)
            {
                throw translated;
            }
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    public async ValueTask ExecuteBatchAsync(
        IReadOnlyList<BatchedStatement> statements,
        CancellationToken cancellationToken = default
    )
    {
        var owns = _running.Enter();

        try
        {
            callers?.ThrowIfUnusable(isReading: _reading.IsRunning);

            var sent = statements.Select(x => x.Statement).ToArray();
            var questions = await CheckSessionAsync(sent, cancellationToken).ConfigureAwait(false);

            await using var envelope = Envelope(sent, questions);

            try
            {
                await envelope.AnswerAsync(statements, cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException x)
                when (PostgreSqlFailure.Translate(x, envelope.FailingStatement()) is { } translated)
            {
                throw translated;
            }
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    // A call runs from one row asked for to the next, not while the caller holds a row: the first one includes the
    // start of the statement, the last one what the driver still reads when the reader is disposed.
    public async IAsyncEnumerable<TRow> QueryAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var owns = _running.Enter();

        try
        {
            await using var opened = await OpenReadingAsync(statement, cancellationToken)
                .ConfigureAwait(false);

            try
            {
                var fieldReader = new PostgreSqlFieldReader(opened.Reader);

                while (await opened.ReadAsync(cancellationToken).ConfigureAwait(false))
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

                    if (!IsStillAt(opened.Number))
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

                if (owns)
                {
                    await CloseReaderAsync(opened).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    // Reads every row in one call without per-row re-entry, boxing or copying the collected list (081).
    public async ValueTask<IReadOnlyList<TRow>> QueryListAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    )
    {
        var owns = _running.Enter();

        try
        {
            await using var opened = await OpenReadingAsync(statement, cancellationToken)
                .ConfigureAwait(false);

            try
            {
                var fieldReader = new PostgreSqlFieldReader(opened.Reader);
                var rows = default(List<TRow>);

                while (await opened.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    (rows ??= []).Add(materialize(fieldReader));
                }

                return rows is null ? [] : rows;
            }
            finally
            {
                await CloseReaderAsync(opened).ConfigureAwait(false);
            }
        }
        finally
        {
            await LeaveAsync(owns).ConfigureAwait(false);
        }
    }

    private async ValueTask<OpenedReading> OpenReadingAsync(
        AdmittedStatement statement,
        CancellationToken cancellationToken
    )
    {
        callers?.ThrowIfUnusable(isReading: _reading.IsRunning);

        var questions = await CheckSessionAsync([statement], cancellationToken)
            .ConfigureAwait(false);

        var isAlone = settings.Count == 0 && questions is null;

        // One of the two: a batch when settings or questions have to go with the statement.
        var command = isAlone ? CreateCommand(statement.Prepared) : null;
        var envelope = isAlone ? null : Envelope([statement], questions);

        try
        {
            var reader = await OpenReaderAsync(
                    command,
                    envelope,
                    statement.Prepared,
                    cancellationToken
                )
                .ConfigureAwait(false);

            return new OpenedReading(
                reader,
                _reading.Start(reader),
                command,
                envelope,
                statement.Prepared
            );
        }
        catch
        {
            await DisposeSourceAsync(command, envelope).ConfigureAwait(false);
            throw;
        }
    }

    private async ValueTask CloseReaderAsync(OpenedReading opened)
    {
        if (_reading.Is(opened.Number))
        {
            var isOurs = IsStillAt(opened.Number);
            _reading.Take();

            if (isOurs)
            {
                await opened.Reader.DisposeAsync().ConfigureAwait(false);
            }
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

    // Without a level, the call is the one of a transaction without options.
    private ValueTask<NpgsqlTransaction> BeginTransactionAsync(
        IsolationLevel? isolation,
        CancellationToken cancellationToken
    ) =>
        isolation is { } level
            ? connection.BeginTransactionAsync(level, cancellationToken)
            : connection.BeginTransactionAsync(cancellationToken);

    // A transaction that could still write is not left begun.
    private async ValueTask ForbidWritesAsync(bool owns, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = CreateCommand(new SqlStatement(ReadOnly));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await IgnoreFailureAsync(DiscardTransactionAsync(owns)).ConfigureAwait(false);
            throw;
        }
    }

    private NpgsqlCommand CreateCommand(SqlStatement statement)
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
        SqlStatement? statement,
        StatementEnvelope? envelope,
        Func<TSource, CancellationToken, Task<TAnswer>> ask,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await ask(source, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException x)
            when (PostgreSqlFailure.Translate(
                    x,
                    envelope is null ? statement : envelope.FailingStatement()
                )
                    is { } translated
            )
        {
            throw translated;
        }
    }

    private StatementEnvelope Envelope(AdmittedStatement[] statements, SessionQuestions? questions)
    {
        var envelope = new StatementEnvelope(
            statements,
            settings,
            questions,
            connection,
            Transaction
        );

        foreach (var statement in statements)
        {
            if (WaitsWithoutLimit(statement.Prepared))
            {
                envelope.WaitWithoutLimit();
            }
        }

        return envelope;
    }

    private static ValueTask<NpgsqlDataReader> OpenReaderAsync(
        NpgsqlCommand? command,
        StatementEnvelope? envelope,
        SqlStatement statement,
        CancellationToken cancellationToken
    ) =>
        NamingMismatchAsync(
            (command, envelope),
            statement,
            envelope,
            static (x, token) =>
                x.command?.ExecuteReaderAsync(token) ?? x.envelope!.OpenReaderAsync(token),
            cancellationToken
        );

    private bool WaitsWithoutLimit(SqlStatement statement) =>
        statement.MayTakeLong && !namesTimeLimit;

    // What has to hold in the database before statements that go together, any of which may depend on the session: asked
    // here, or given back to be asked in their batch.
    private async ValueTask<SessionQuestions?> CheckSessionAsync(
        AdmittedStatement[] statements,
        CancellationToken cancellationToken
    )
    {
        // Every statement of every session passes here: nothing is made for one that depends on nothing.
        var (isPoliced, dependsOnValues) = NeedsOf(statements);
        var gate = isPoliced ? GateOf(statements) : null;

        var policyQuestions = isPoliced
            ? await CheckPoliciesAsync(statements, cancellationToken).ConfigureAwait(false)
            : null;

        // Each time, for the application may take a turn between two calls.
        var values = dependsOnValues ? callers?.Values : null;

        return policyQuestions is null && gate is null && values is null
            ? null
            : new SessionQuestions(
                policyQuestions,
                values,
                gate,
                setsSavepoint: IsInTransactionOfCallersConnection
            );
    }

    private static (bool IsPoliced, bool DependsOnValues) NeedsOf(AdmittedStatement[] statements)
    {
        var isPoliced = false;
        var dependsOnValues = false;

        foreach (var statement in statements)
        {
            isPoliced |= statement.Prepared.PolicedTables.Count > 0;
            dependsOnValues |= statement.DependsOnSessionValues;
        }

        return (isPoliced, dependsOnValues);
    }

    // A session of a data source asks once for it. So it asks alone, as does one over a connection that was given no
    // transaction: the connection may be in one that Goodb cannot see, which a question that fails would end.
    private async ValueTask<PolicyQuestions?> CheckPoliciesAsync(
        AdmittedStatement[] statements,
        CancellationToken cancellationToken
    )
    {
        if (IsInTransactionOfCallersConnection)
        {
            return PolicyQuestions.Of(statements, policies);
        }

        foreach (var statement in statements)
        {
            if (statement.Prepared.PolicedTables.Count == 0)
            {
                continue;
            }

            await policies
                .EnsureHeldAsync(
                    connection,
                    Transaction,
                    statement.Prepared.PolicedTables,
                    cancellationToken
                )
                .ConfigureAwait(false);

            await policies
                .EnsureViewsHeldAsync(
                    connection,
                    Transaction,
                    statement.Prepared.PolicedViews,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        return null;
    }

    // Each command on a table that is left to the role (069) once, for all the statements that go together.
    private RoleGate? GateOf(AdmittedStatement[] statements)
    {
        var left = default(List<TableLeftToRole>);

        foreach (var statement in statements)
        {
            if (statement.Prepared.PolicedTables.Count == 0)
            {
                continue;
            }

            var tables = LeftToRole(statement);

            if (tables.Count > 0)
            {
                (left ??= []).AddRange(tables);
            }
        }

        return left is null ? null : new RoleGate([.. left.DistinctBy(x => (x.Table, x.Command))]);
    }

    // Those that the session of Goodb said it holds no values of, or, for a session without any that is used
    // directly, every one of them.
    private IReadOnlyList<TableLeftToRole> LeftToRole(AdmittedStatement statement)
    {
        if (statement.TablesLeftToRole.Count > 0 || HoldsValues)
        {
            return statement.TablesLeftToRole;
        }

        return
        [
            .. statement.Prepared.PolicedTables.SelectMany(x =>
                x.AskedFor(statement.Prepared.CommandsOn(x)).Select(y => LeftToRoleFor(x, y))
            ),
        ];
    }

    private static TableLeftToRole LeftToRoleFor(PolicedTable table, PolicyCommands command) =>
        RoleAdmission.LeftToRole(
            table,
            command,
            $"'{table.Entity}' has a policy, and the session holds no values"
                + $"{RoleAdmission.Needing(command)}: open it with OpenSessionAsync(values).",
            databaseHasRoles: true
        );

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

    private static ValueTask DisposeSourceAsync(
        NpgsqlCommand? command,
        StatementEnvelope? envelope
    ) =>
        command is not null ? command.DisposeAsync()
        : envelope is not null ? envelope.DisposeAsync()
        : ValueTask.CompletedTask;

    private readonly struct OpenedReading(
        NpgsqlDataReader reader,
        int reading,
        NpgsqlCommand? command,
        StatementEnvelope? envelope,
        SqlStatement statement
    ) : IAsyncDisposable
    {
        public NpgsqlDataReader Reader => reader;

        public int Number => reading;

        public ValueTask<bool> ReadAsync(CancellationToken cancellationToken) =>
            NamingMismatchAsync(
                reader,
                statement,
                envelope,
                static (x, token) => x.ReadAsync(token),
                cancellationToken
            );

        public ValueTask DisposeAsync() => DisposeSourceAsync(command, envelope);
    }
}
