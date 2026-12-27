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

    public ValueTask<TEntity?> GetAsync<TEntity>(
        object key,
        CancellationToken cancellationToken = default
    )
        where TEntity : class
    {
        var binding = EntityBindings.Get<TEntity>();
        var statement = Admit(binding.SelectByKey(db.Dialect, key));

        return FirstOrDefaultAsync(statement, binding.Materialize, cancellationToken);
    }

    public TValues SessionValues<TValues>()
        where TValues : class, ISessionValues => values.RecordOf<TValues>();

    // What is left to the role is judged with each statement of the unit, which carries it.
    public void RequirePolicies(IReadOnlyList<PolicedTable> tables) =>
        values.Admit(tables, db.HoldsPolicies);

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

        throw new InvalidOperationException("The command returned no row.");
    }

    // Authored update/delete: returns the affected-row count (0 on a stale concurrency token).
    public ValueTask<int> ExecuteWriteAsync(
        PreparedStatement statement,
        CancellationToken cancellationToken = default
    )
    {
        var write = db.ExecuteAsync(Admit(statement), cancellationToken);
        return _transaction is null ? write : _transaction.ObserveAsync(write);
    }

    public async ValueTask<ISessionTransaction> BeginTransactionAsync(
        CancellationToken cancellationToken = default
    )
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

        return await BeginAsync(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<ISessionTransaction> JoinOrBeginTransactionAsync(
        CancellationToken cancellationToken = default
    ) =>
        _transaction is null
            ? BeginAsync(cancellationToken)
            : new ValueTask<ISessionTransaction>(new JoinedTransaction(_transaction));

    public ValueTask DisposeAsync()
    {
        _transaction?.Abandon();
        _transaction = null;
        return db.DisposeAsync();
    }

    /// <summary>Refuses a lock that would end with its statement (059). A transaction of the caller holds it too (051).</summary>
    internal void RequireTransaction()
    {
        if (_transaction is null && !db.InCallersTransaction)
        {
            throw new InvalidOperationException(
                "The unit locks rows until its transaction ends, and the session has none. Begin one with "
                    + "BeginTransactionAsync and read the rows inside it."
            );
        }
    }

    // What has to hold before a statement is sent, and the statement as it is sent: with what the database has to
    // judge of it (065).
    private PreparedStatement Admit(PreparedStatement statement)
    {
        var left = values.Admit(statement.PolicedTables, db.HoldsPolicies);

        if (statement.LocksRows)
        {
            RequireTransaction();
        }

        return left.Count == 0 ? statement : statement.LeavingToRole(left);
    }

    /// <summary>Returns the session to one commit per unit after its transaction ended.</summary>
    internal void TransactionEnded() => _transaction = null;

    /// <summary>Ties the rows to the active transaction, if any, so that a failed read forbids its commit.</summary>
    internal IAsyncEnumerable<TRow> ObserveAsync<TRow>(IAsyncEnumerable<TRow> rows) =>
        _transaction is null ? rows : _transaction.ObserveAsync(rows);

    // A transaction of its own, or a savepoint of the one of the caller: the driver session knows which.
    private async ValueTask<ISessionTransaction> BeginAsync(CancellationToken cancellationToken)
    {
        await db.BeginAsync(cancellationToken).ConfigureAwait(false);
        _transaction = new SessionTransaction(this, db);

        return _transaction;
    }

    private async ValueTask<TRow?> FirstOrDefaultAsync<TRow>(
        PreparedStatement statement,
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
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    ) => ObserveAsync(db.QueryAsync(statement, materialize, cancellationToken));
}
