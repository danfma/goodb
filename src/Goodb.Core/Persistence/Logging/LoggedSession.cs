using System;
using System.Collections.Generic;
using System.Diagnostics;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Microsoft.Extensions.Logging;

namespace Goodb.Core.Persistence.Logging;

/// <summary>
/// A session that logs what it asks of another one. It holds no state of its own, so what the other session does with two
/// calls at once, or with being disposed while one runs, is what happens.
/// </summary>
internal sealed class LoggedSession(IDbSession session, SqlLog log) : IDbSession
{
    public DialectId Dialect => session.Dialect;

    // Forwarded, though the interface has a default: that one would refuse the tables whose policy holds everywhere.
    public bool HoldsPolicies => session.HoldsPolicies;

    public ValueTask BeginAsync(CancellationToken cancellationToken = default) =>
        log.IsListening
            ? ObserveAsync(
                session.BeginAsync,
                "begin",
                SqlLogMessages.TransactionBegun,
                cancellationToken
            )
            : session.BeginAsync(cancellationToken);

    // Forwarded, though the interface has a default: that one would take no lock.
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
                SqlLogMessages.TransactionCommitted,
                cancellationToken
            )
            : session.CommitAsync(cancellationToken);

    public ValueTask RollbackAsync(CancellationToken cancellationToken = default) =>
        log.IsListening
            ? ObserveAsync(
                session.RollbackAsync,
                "rollback",
                SqlLogMessages.TransactionRolledBack,
                cancellationToken
            )
            : session.RollbackAsync(cancellationToken);

    public IAsyncEnumerable<TRow> QueryAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    ) =>
        log.IsListening
            ? new LoggedRows<TRow>(session, log, statement, materialize, cancellationToken)
            : session.QueryAsync(statement, materialize, cancellationToken);

    public ValueTask<int> ExecuteAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken = default
    ) =>
        log.IsListening
            ? ExecuteLoggedAsync(statement, cancellationToken)
            : session.ExecuteAsync(statement, cancellationToken);

    public ValueTask DisposeAsync() => session.DisposeAsync();

    private async ValueTask<int> ExecuteLoggedAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken
    )
    {
        var entry = log.Entry(statement, Stopwatch.GetTimestamp());
        var affected = await ExecuteAsync(entry, cancellationToken).ConfigureAwait(false);

        entry.Executed(affected);

        return affected;
    }

    private async ValueTask<int> ExecuteAsync(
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

    private async ValueTask ObserveAsync(
        Func<CancellationToken, ValueTask> call,
        string operation,
        Action<ILogger, double> succeeded,
        CancellationToken cancellationToken
    )
    {
        var started = Stopwatch.GetTimestamp();

        try
        {
            await call(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var elapsed = Elapsed(started);
            SqlLogMessages.TransactionCancelled(log.Logger, operation, elapsed);

            throw;
        }
        catch (Exception exception)
        {
            var elapsed = Elapsed(started);
            SqlLogMessages.TransactionFailed(log.Logger, exception, operation, elapsed);

            throw;
        }

        succeeded(log.Logger, Elapsed(started));
    }

    private static double Elapsed(long started) =>
        Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
