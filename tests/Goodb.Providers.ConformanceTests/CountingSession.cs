using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A session that hands everything to a real one and counts the queries that it was asked.</summary>
internal sealed class CountingSession(IDbSession inner) : IDbSession
{
    public int QueryCount { get; private set; }

    public DialectId Dialect => inner.Dialect;

    public bool HoldsPolicies => inner.HoldsPolicies;

    public bool InCallersTransaction => inner.InCallersTransaction;

    public bool CommitsBatchAsOne => inner.CommitsBatchAsOne;

    public ValueTask BeginAsync(CancellationToken cancellationToken = default) =>
        inner.BeginAsync(cancellationToken);

    public ValueTask BeginAsync(
        SessionTransactionOptions options,
        CancellationToken cancellationToken = default
    ) => inner.BeginAsync(options, cancellationToken);

    public ValueTask<IDbCheckpoint> SetCheckpointAsync(
        CancellationToken cancellationToken = default
    ) => inner.SetCheckpointAsync(cancellationToken);

    public ValueTask LockSchemaAsync(CancellationToken cancellationToken = default) =>
        inner.LockSchemaAsync(cancellationToken);

    public ValueTask CommitAsync(CancellationToken cancellationToken = default) =>
        inner.CommitAsync(cancellationToken);

    public ValueTask RollbackAsync(CancellationToken cancellationToken = default) =>
        inner.RollbackAsync(cancellationToken);

    public IAsyncEnumerable<TRow> QueryAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    )
    {
        QueryCount++;

        return inner.QueryAsync(statement, materialize, cancellationToken);
    }

    public ValueTask<IReadOnlyList<TRow>> QueryListAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    )
    {
        QueryCount++;

        return inner.QueryListAsync(statement, materialize, cancellationToken);
    }

    public ValueTask<int> ExecuteAsync(
        AdmittedStatement statement,
        CancellationToken cancellationToken = default
    ) => inner.ExecuteAsync(statement, cancellationToken);

    public ValueTask ExecuteBatchAsync(
        IReadOnlyList<BatchedStatement> statements,
        CancellationToken cancellationToken = default
    ) => inner.ExecuteBatchAsync(statements, cancellationToken);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
