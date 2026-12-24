using System;
using System.Collections.Generic;
using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Persistence;

/// <summary>
/// A connection scope over a single <see cref="IDbSession"/>: a read identity map + an executor for authored
/// GoodbQL queries and commands, which run inside the explicit transaction while one is active and commit on
/// their own otherwise. No change-tracking, no snapshots, no auto-persist — writes are explicit authored
/// commands. Materialized results are immutable.
/// </summary>
internal sealed class Session(IDbSession db) : ISession
{
    private readonly Dictionary<(Type, object), object> _identityMap = [];

    private SessionTransaction? _transaction;

    public DialectId Dialect => db.Dialect;

    public async ValueTask<TEntity?> GetAsync<TEntity>(
        object key,
        CancellationToken cancellationToken = default
    )
        where TEntity : class
    {
        if (_identityMap.TryGetValue((typeof(TEntity), key), out var existing))
        {
            return (TEntity)existing;
        }

        var binding = EntityBindings.Get<TEntity>();
        await foreach (
            var entity in ReadAsync(
                    binding.SelectByKey(db.Dialect, key),
                    binding.Materialize,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            _identityMap[(typeof(TEntity), key)] = entity;
            return entity;
        }

        return null;
    }

    public IAsyncEnumerable<TResult> QueryAsync<TResult>(
        CompiledQuery<TResult> query,
        CancellationToken cancellationToken = default
    ) =>
        new SessionRows<TResult>(
            this,
            db.QueryAsync(query.Statement, query.Materialize, cancellationToken)
        );

    public async ValueTask<TResult?> QuerySingleOrDefaultAsync<TResult>(
        CompiledQuery<TResult> query,
        CancellationToken cancellationToken = default
    )
    {
        await foreach (
            var row in ReadAsync(query.Statement, query.Materialize, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            return row;
        }

        return default;
    }

    // Authored write command; INSERT … RETURNING yields one row.
    public async ValueTask<TResult> ExecuteCommandAsync<TResult>(
        CompiledCommand<TResult> command,
        CancellationToken cancellationToken = default
    )
    {
        await foreach (
            var row in ReadAsync(command.Statement, command.Materialize, cancellationToken)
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
        var write = db.ExecuteAsync(statement, cancellationToken);
        return _transaction is null ? write : _transaction.ObserveAsync(write);
    }

    public async ValueTask<ISessionTransaction> BeginTransactionAsync(
        CancellationToken cancellationToken = default
    )
    {
        if (_transaction is not null)
        {
            throw new InvalidOperationException(
                "The session already has an active transaction. Commit or dispose it first, or open another "
                    + "session for an independent transaction."
            );
        }

        await db.BeginAsync(cancellationToken).ConfigureAwait(false);
        _identityMap.Clear();
        _transaction = new SessionTransaction(this, db);
        return _transaction;
    }

    public ValueTask<ISessionTransaction> JoinOrBeginTransactionAsync(
        CancellationToken cancellationToken = default
    ) =>
        _transaction is null
            ? BeginTransactionAsync(cancellationToken)
            : new ValueTask<ISessionTransaction>(new JoinedTransaction(_transaction));

    public ValueTask DisposeAsync()
    {
        _transaction?.Abandon();
        _transaction = null;
        return db.DisposeAsync();
    }

    /// <summary>Returns the session to one commit per unit after its transaction ended.</summary>
    /// <remarks>
    /// The identity map never crosses a transaction boundary: what was read before it may have been changed or
    /// rolled back since, and a write computed from it would silently overwrite newer data.
    /// </remarks>
    internal void TransactionEnded()
    {
        _transaction = null;
        _identityMap.Clear();
    }

    /// <summary>Ties the rows to the active transaction, if any, so that a failed read forbids its commit.</summary>
    internal IAsyncEnumerable<TRow> ObserveAsync<TRow>(IAsyncEnumerable<TRow> rows) =>
        _transaction is null ? rows : _transaction.ObserveAsync(rows);

    // For reads enumerated at once; a stream handed to the caller goes through SessionRows instead.
    private IAsyncEnumerable<TRow> ReadAsync<TRow>(
        PreparedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken
    ) => ObserveAsync(db.QueryAsync(statement, materialize, cancellationToken));
}
