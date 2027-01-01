using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A data source that hands everything to a real one and keeps the statements and the settings that it was given.</summary>
internal sealed class ReceivedStatements(IDataSource dataSource) : IDataSource
{
    private readonly List<AdmittedStatement> _admitted = [];

    /// <summary>The statements as they were admitted.</summary>
    public IReadOnlyList<AdmittedStatement> Admitted => _admitted;

    public IReadOnlyList<SqlStatement> Statements => [.. _admitted.Select(x => x.Prepared)];

    /// <summary>What the first transaction that is begun waits for.</summary>
    public Task? FirstBeginWaitsFor { get; set; }

    /// <summary>The settings of the session that was opened last.</summary>
    public IReadOnlyList<SessionSetting> Settings { get; private set; } = [];

    public async ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default) =>
        new Session(await dataSource.OpenAsync(cancellationToken), this);

    public async ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<SessionSetting> settings,
        CancellationToken cancellationToken = default
    )
    {
        Settings = settings;

        return new Session(await dataSource.OpenAsync(settings, cancellationToken), this);
    }

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();

    private async ValueTask WaitToBeginAsync()
    {
        var wait = FirstBeginWaitsFor;
        FirstBeginWaitsFor = null;

        if (wait is not null)
        {
            await wait;
        }
    }

    private sealed class Session(IDbSession session, ReceivedStatements received) : IDbSession
    {
        public DialectId Dialect => session.Dialect;

        public bool HoldsPolicies => session.HoldsPolicies;

        public bool InCallersTransaction => session.InCallersTransaction;

        public bool CommitsBatchAsOne => session.CommitsBatchAsOne;

        public ValueTask ExecuteBatchAsync(
            IReadOnlyList<BatchedStatement> batched,
            CancellationToken cancellationToken = default
        )
        {
            received._admitted.AddRange(batched.Where(x => !x.ReadsRow).Select(x => x.Statement));

            return session.ExecuteBatchAsync(batched, cancellationToken);
        }

        public async ValueTask BeginAsync(CancellationToken cancellationToken = default)
        {
            await received.WaitToBeginAsync();
            await session.BeginAsync(cancellationToken);
        }

        public async ValueTask BeginAsync(
            SessionTransactionOptions options,
            CancellationToken cancellationToken = default
        )
        {
            await received.WaitToBeginAsync();
            await session.BeginAsync(options, cancellationToken);
        }

        public ValueTask<IDbCheckpoint> SetCheckpointAsync(
            CancellationToken cancellationToken = default
        ) => session.SetCheckpointAsync(cancellationToken);

        public ValueTask LockSchemaAsync(CancellationToken cancellationToken = default) =>
            session.LockSchemaAsync(cancellationToken);

        public ValueTask CommitAsync(CancellationToken cancellationToken = default) =>
            session.CommitAsync(cancellationToken);

        public ValueTask RollbackAsync(CancellationToken cancellationToken = default) =>
            session.RollbackAsync(cancellationToken);

        public IAsyncEnumerable<TRow> QueryAsync<TRow>(
            AdmittedStatement statement,
            RowMaterializer<TRow> materialize,
            CancellationToken cancellationToken = default
        ) => session.QueryAsync(statement, materialize, cancellationToken);

        public ValueTask<IReadOnlyList<TRow>> QueryListAsync<TRow>(
            AdmittedStatement statement,
            RowMaterializer<TRow> materialize,
            CancellationToken cancellationToken = default
        ) => session.QueryListAsync(statement, materialize, cancellationToken);

        public ValueTask<int> ExecuteAsync(
            AdmittedStatement statement,
            CancellationToken cancellationToken = default
        )
        {
            received._admitted.Add(statement);

            return session.ExecuteAsync(statement, cancellationToken);
        }

        public ValueTask DisposeAsync() => session.DisposeAsync();
    }
}
