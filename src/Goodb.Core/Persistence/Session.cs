using System;
using System.Collections.Generic;
using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Persistence;

/// <summary>
/// A connection scope over a single <see cref="IDbSession"/>: an executor for authored GoodbQL queries and
/// commands, which run inside the explicit transaction while one is active and commit on their own otherwise.
/// It holds no entities: every read goes to the database. Materialized results are immutable.
/// </summary>
internal sealed class Session(IDbSession db, HeldValues values) : ISession
{
    private SessionTransaction? _transaction;

    public DialectId Dialect => db.Dialect;

    // One of the application counts (051).
    private bool HasTransaction => _transaction is not null || db.InCallersTransaction;

    public TValues SessionValues<TValues>()
        where TValues : class, ISessionValues => values.RecordOf<TValues>();

    // What is left to the role is judged with each statement of the unit, which carries it.
    public void RequirePolicies(IReadOnlyList<PolicedTable> tables) =>
        values.Require(tables, db.HoldsPolicies);

    public IAsyncEnumerable<TResult> QueryAsync<TResult>(
        CompiledQuery<TResult> query,
        CancellationToken cancellationToken = default
    )
    {
        var statement = Admit(query.Statement);

        return new SessionRows<TResult>(
            this,
            db.QueryAsync(statement, query.Materialize, cancellationToken),
            query.Statement.LocksRows
        );
    }

    public ValueTask<IReadOnlyList<TResult>> QueryListAsync<TResult>(
        CompiledQuery<TResult> query,
        CancellationToken cancellationToken = default
    )
    {
        var rows = db.QueryListAsync(Admit(query.Statement), query.Materialize, cancellationToken);

        return _transaction is null ? rows : _transaction.ObserveAsync(rows);
    }

    public ValueTask<TResult?> QuerySingleOrDefaultAsync<TResult>(
        CompiledQuery<TResult> query,
        CancellationToken cancellationToken = default
    )
    {
        var statement = Admit(query.Statement);

        return FirstOrDefaultAsync(statement, query.Materialize, cancellationToken);
    }

    // Authored write command; INSERT … RETURNING yields one row.
    public async ValueTask<TResult> ExecuteCommandAsync<TResult>(
        CompiledCommand<TResult> command,
        CancellationToken cancellationToken = default
    )
    {
        var statement = Admit(command.Statement);

        await foreach (
            var row in ReadAsync(statement, command.Materialize, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            return row;
        }

        // The statement ran, so what the mutation wrote before it, or in it, is part of one that failed (070).
        ForbidCommit();

        throw NoRow();
    }

    // Authored update/delete: returns the affected-row count (0 on a stale concurrency token).
    public ValueTask<int> ExecuteWriteAsync(
        SqlStatement statement,
        CancellationToken cancellationToken = default
    )
    {
        var write = db.ExecuteAsync(Admit(statement), cancellationToken);
        return _transaction is null ? write : _transaction.ObserveAsync(write);
    }

    public async ValueTask ExecuteBatchAsync(
        StatementBatch batch,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(batch);

        using var claim = batch.Claim();

        // Every statement is admitted before any is sent.
        foreach (var batched in batch.Statements)
        {
            batched.Admit(LeftToRole(batched.Statement.Prepared));
        }

        // Nothing is begun (070): without a transaction, what the provider does with a batch is what is kept.
        if (_transaction is null)
        {
            await db.ExecuteBatchAsync(claim.Send(), cancellationToken).ConfigureAwait(false);
            RequireRows(batch);

            return;
        }

        var transaction = _transaction;

        await transaction
            .ObserveAsync(db.ExecuteBatchAsync(claim.Send(), cancellationToken))
            .ConfigureAwait(false);

        // What follows a missing row may have run, so the transaction keeps no part of the batch.
        if (batch.Statements.Any(x => x.LacksRow))
        {
            transaction.ForbidCommit();
        }

        RequireRows(batch);
    }

    public void ForbidCommit() => _transaction?.ForbidCommit();

    public async ValueTask<ISessionTransaction> BeginTransactionAsync(
        CancellationToken cancellationToken = default
    )
    {
        RequireNoTransaction();

        return await BeginAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<ISessionTransaction> BeginTransactionAsync(
        SessionTransactionOptions options,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        RequireNoTransaction();

        await db.BeginAsync(options, cancellationToken).ConfigureAwait(false);

        return TrackTransaction();
    }

    public ValueTask<ISessionTransaction> JoinOrBeginTransactionAsync(
        CancellationToken cancellationToken = default
    ) =>
        _transaction is null
            ? BeginAsync(cancellationToken)
            : new ValueTask<ISessionTransaction>(new JoinedTransaction(_transaction));

    public ValueTask<ISessionTransaction> BeginCheckpointAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (!HasTransaction)
        {
            throw new InvalidOperationException(
                "A checkpoint is a savepoint of a transaction, and the session has none. Begin one with "
                    + "BeginTransactionAsync."
            );
        }

        // In a transaction of the application with nothing begun in it, what is begun is the savepoint itself (051).
        return _transaction is null
            ? BeginAsync(cancellationToken)
            : _transaction.SetCheckpointAsync(cancellationToken);
    }

    public void RequireTransactionForCheckpoint()
    {
        if (!HasTransaction)
        {
            throw new InvalidOperationException(
                "The unit has a block 'atomic(mode: \"checkpoint\")', which is a savepoint of a transaction, and the "
                    + "session has none. Begin one with BeginTransactionAsync, or write the block as 'atomic'."
            );
        }
    }

    public void RequireTransactionForLock()
    {
        if (!HasTransaction)
        {
            throw new InvalidOperationException(
                "The mutation takes a lock that lasts until its transaction ends, and the session has none, so the "
                    + "lock would be let go at once. Write the call and what it protects in an 'atomic' block, or "
                    + "begin a transaction with BeginTransactionAsync."
            );
        }
    }

    public ValueTask DisposeAsync()
    {
        _transaction?.Abandon();
        _transaction = null;
        return db.DisposeAsync();
    }

    /// <summary>Refuses a lock that would end with its statement (059). A transaction of the caller holds it too (051).</summary>
    internal void RequireTransaction()
    {
        if (!HasTransaction)
        {
            throw new InvalidOperationException(
                "The unit locks rows until its transaction ends, and the session has none. Begin one with "
                    + "BeginTransactionAsync and read the rows inside it."
            );
        }
    }

    // What has to hold before a statement is sent, and the statement as it is sent: with what the database has to
    // judge of it (065).
    private AdmittedStatement Admit(SqlStatement statement) =>
        new(statement, LeftToRole(statement));

    // Judged from the tables of the statement alone, so that nothing that another session left on it counts.
    private IReadOnlyList<TableLeftToRole> LeftToRole(SqlStatement statement)
    {
        var left = values.Admit(statement, db.HoldsPolicies);

        if (statement.LocksRows)
        {
            RequireTransaction();
        }

        return left;
    }

    private static void RequireRows(StatementBatch batch)
    {
        foreach (var batched in batch.Statements)
        {
            if (batched.LacksRow)
            {
                throw NoRow();
            }
        }
    }

    private static InvalidOperationException NoRow() => new("The command returned no row.");

    /// <summary>Returns the session to one commit per unit after its transaction ended.</summary>
    internal void TransactionEnded() => _transaction = null;

    /// <summary>Ties the rows to the active transaction, if any, so that a failed read forbids its commit.</summary>
    internal IAsyncEnumerable<TRow> ObserveAsync<TRow>(IAsyncEnumerable<TRow> rows) =>
        _transaction is null ? rows : _transaction.ObserveAsync(rows);

    // A transaction of its own, or a savepoint of the one of the caller: the driver session knows which.
    private async ValueTask<ISessionTransaction> BeginAsync(CancellationToken cancellationToken)
    {
        await db.BeginAsync(cancellationToken).ConfigureAwait(false);

        return TrackTransaction();
    }

    private SessionTransaction TrackTransaction() =>
        _transaction = new SessionTransaction(this, db);

    private void RequireNoTransaction()
    {
        // Joining it would be a promise that cannot be kept: nothing stops the caller from committing a part that was
        // left without commit.
        if (db.InCallersTransaction)
        {
            throw new InvalidOperationException(
                "The session already has the transaction that it was created with, which its creator commits or rolls "
                    + "back. For several calls that succeed or fail together inside it, use "
                    + "JoinOrBeginTransactionAsync."
            );
        }

        if (_transaction is not null)
        {
            throw new InvalidOperationException(
                "The session already has an active transaction. Commit or dispose it first, or open another "
                    + "session for an independent transaction."
            );
        }
    }

    private async ValueTask<TRow?> FirstOrDefaultAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    )
    {
        await foreach (
            var row in ReadAsync(statement, materialize, cancellationToken).ConfigureAwait(false)
        )
        {
            return row;
        }

        return default;
    }

    // For reads enumerated at once; a stream handed to the caller goes through SessionRows instead.
    private IAsyncEnumerable<TRow> ReadAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    ) => ObserveAsync(db.QueryAsync(statement, materialize, cancellationToken));
}
