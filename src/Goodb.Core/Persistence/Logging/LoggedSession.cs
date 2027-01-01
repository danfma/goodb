using System;
using System.Collections.Generic;
using System.Diagnostics;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Microsoft.Extensions.Logging;

namespace Goodb.Core.Persistence.Logging;

/// <summary>
/// A session that logs what it asks of another one. It holds no state of its own, so what the other session does with two
/// calls at once, or with being disposed while one runs, is what happens.
/// </summary>
internal sealed class LoggedSession(IDbSession session, SqlLog log) : IDbSession
{
    public DialectId Dialect => session.Dialect;

    public bool HoldsPolicies => session.HoldsPolicies;

    public bool InCallersTransaction => session.InCallersTransaction;

    public bool CommitsBatchAsOne => session.CommitsBatchAsOne;

    public ValueTask BeginAsync(CancellationToken cancellationToken = default) =>
        log.IsListening
            ? ObserveAsync(
                session.BeginAsync,
                "begin",
                InCallersTransaction
                    ? SqlLogMessages.SavepointSet
                    : SqlLogMessages.TransactionBegun,
                cancellationToken
            )
            : session.BeginAsync(cancellationToken);

    public ValueTask BeginAsync(
        SessionTransactionOptions options,
        CancellationToken cancellationToken = default
    ) =>
        log.IsListening
            ? ObserveAsync(
                token => session.BeginAsync(options, token),
                "begin",
                SqlLogMessages.TransactionBegun,
                cancellationToken
            )
            : session.BeginAsync(options, cancellationToken);

    public async ValueTask<IDbCheckpoint> SetCheckpointAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (!log.IsListening)
        {
            return await session.SetCheckpointAsync(cancellationToken).ConfigureAwait(false);
        }

        var checkpoint = await ObserveAsync(
                session.SetCheckpointAsync,
                "savepoint",
                SqlLogMessages.SavepointSet,
                cancellationToken
            )
            .ConfigureAwait(false);

        return new LoggedCheckpoint(checkpoint, this);
    }

    public ValueTask LockSchemaAsync(CancellationToken cancellationToken = default) =>
        log.IsListening
            ? ObserveAsync(
                session.LockSchemaAsync,
                "schema lock",
                SqlLogMessages.SchemaLocked,
                cancellationToken
            )
            : session.LockSchemaAsync(cancellationToken);

    public ValueTask CommitAsync(CancellationToken cancellationToken = default) =>
        log.IsListening
            ? ObserveAsync(
                session.CommitAsync,
                "commit",
                InCallersTransaction
                    ? SqlLogMessages.SavepointReleased
                    : SqlLogMessages.TransactionCommitted,
                cancellationToken
            )
            : session.CommitAsync(cancellationToken);

    public ValueTask RollbackAsync(CancellationToken cancellationToken = default) =>
        log.IsListening
            ? ObserveAsync(
                session.RollbackAsync,
                "rollback",
                InCallersTransaction
                    ? SqlLogMessages.SavepointRolledBack
                    : SqlLogMessages.TransactionRolledBack,
                cancellationToken
            )
            : session.RollbackAsync(cancellationToken);

    public IAsyncEnumerable<TRow> QueryAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    ) =>
        log.IsListening
            ? new LoggedRows<TRow>(session, log, statement, materialize, cancellationToken)
            : session.QueryAsync(statement, materialize, cancellationToken);

    public ValueTask<IReadOnlyList<TRow>> QueryListAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    ) =>
        log.IsListening
            ? QueryListLoggedAsync(statement, materialize, cancellationToken)
            : session.QueryListAsync(statement, materialize, cancellationToken);

    public ValueTask<int> ExecuteAsync(
        AdmittedStatement statement,
        CancellationToken cancellationToken = default
    ) =>
        log.IsListening
            ? ExecuteLoggedAsync(statement, cancellationToken)
            : session.ExecuteAsync(statement, cancellationToken);

    // Where the provider has no batches, each statement is run, and so logged, through this session.
    public ValueTask ExecuteBatchAsync(
        IReadOnlyList<BatchedStatement> statements,
        CancellationToken cancellationToken = default
    )
    {
        if (!log.IsListening)
        {
            return session.ExecuteBatchAsync(statements, cancellationToken);
        }

        return session.CommitsBatchAsOne
            ? ExecuteBatchLoggedAsync(statements, cancellationToken)
            : StatementsInTurn.ExecuteAsync(this, statements, cancellationToken);
    }

    public ValueTask DisposeAsync() => session.DisposeAsync();

    private async ValueTask ExecuteBatchLoggedAsync(
        IReadOnlyList<BatchedStatement> statements,
        CancellationToken cancellationToken
    )
    {
        var entries = new LoggedBatch(log, statements);

        try
        {
            await session.ExecuteBatchAsync(statements, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var cancelled =
                exception is OperationCanceledException
                && cancellationToken.IsCancellationRequested;

            entries.Failed(exception, cancelled);

            throw;
        }

        entries.Executed();
    }

    private async ValueTask<IReadOnlyList<TRow>> QueryListLoggedAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    )
    {
        var entry = log.Entry(statement, Stopwatch.GetTimestamp());
        var read = 0;

        var rows = await QueryListNotingFailureAsync(
                entry,
                reader =>
                {
                    var row = materialize(reader);
                    read++;

                    return row;
                },
                () => read,
                cancellationToken
            )
            .ConfigureAwait(false);

        entry.Executed(rows.Count);

        return rows;
    }

    private async ValueTask<IReadOnlyList<TRow>> QueryListNotingFailureAsync<TRow>(
        StatementEntry entry,
        RowMaterializer<TRow> materialize,
        Func<int> rowsRead,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await session
                .QueryListAsync(entry.Statement, materialize, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var cancelled =
                exception is OperationCanceledException
                && cancellationToken.IsCancellationRequested;

            entry.Failed(exception, rowsRead(), cancelled);

            throw;
        }
    }

    private async ValueTask<int> ExecuteLoggedAsync(
        AdmittedStatement statement,
        CancellationToken cancellationToken
    )
    {
        var entry = log.Entry(statement, Stopwatch.GetTimestamp());

        var affected = await ExecuteNotingFailureAsync(entry, cancellationToken)
            .ConfigureAwait(false);

        entry.Executed(affected);

        return affected;
    }

    private async ValueTask<int> ExecuteNotingFailureAsync(
        StatementEntry entry,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await session
                .ExecuteAsync(entry.Statement, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var cancelled =
                exception is OperationCanceledException
                && cancellationToken.IsCancellationRequested;

            entry.Failed(exception, rows: 0, cancelled);

            throw;
        }
    }

    internal async ValueTask ObserveAsync(
        Func<CancellationToken, ValueTask> call,
        string operation,
        Action<ILogger, double> succeeded,
        CancellationToken cancellationToken
    ) =>
        await ObserveAsync(
                async token =>
                {
                    await call(token).ConfigureAwait(false);

                    return true;
                },
                operation,
                succeeded,
                cancellationToken
            )
            .ConfigureAwait(false);

    private async ValueTask<TResult> ObserveAsync<TResult>(
        Func<CancellationToken, ValueTask<TResult>> call,
        string operation,
        Action<ILogger, double> succeeded,
        CancellationToken cancellationToken
    )
    {
        var started = Stopwatch.GetTimestamp();

        var result = await ObserveFailureAsync(call, operation, started, cancellationToken)
            .ConfigureAwait(false);

        succeeded(log.Logger, SqlLog.Elapsed(started));

        return result;
    }

    private async ValueTask<TResult> ObserveFailureAsync<TResult>(
        Func<CancellationToken, ValueTask<TResult>> call,
        string operation,
        long started,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await call(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var elapsed = SqlLog.Elapsed(started);
            SqlLogMessages.TransactionCancelled(log.Logger, operation, elapsed);

            throw;
        }
        catch (Exception exception)
        {
            var elapsed = SqlLog.Elapsed(started);
            SqlLogMessages.TransactionFailed(log.Logger, exception, operation, elapsed);

            throw;
        }
    }
}
