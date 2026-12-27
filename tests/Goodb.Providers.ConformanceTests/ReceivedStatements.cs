using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A data source that hands everything to a real one and keeps the statements and the settings that it was given.</summary>
internal sealed class ReceivedStatements(IDataSource dataSource) : IDataSource
{
    private readonly List<PreparedStatement> _statements = [];

    public IReadOnlyList<PreparedStatement> Statements => _statements;

    /// <summary>The settings of the session that was opened last.</summary>
    public IReadOnlyList<SessionSetting> Settings { get; private set; } = [];

    public async ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default) =>
        new Session(await dataSource.OpenAsync(cancellationToken), _statements);

    public async ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<SessionSetting> settings,
        CancellationToken cancellationToken = default
    )
    {
        Settings = settings;

        return new Session(await dataSource.OpenAsync(settings, cancellationToken), _statements);
    }

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();

    private sealed class Session(IDbSession session, List<PreparedStatement> statements)
        : IDbSession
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
            statements.AddRange(batched.Where(x => !x.ReadsRow).Select(x => x.Statement));

            return session.ExecuteBatchAsync(batched, cancellationToken);
        }

        public ValueTask BeginAsync(CancellationToken cancellationToken = default) =>
            session.BeginAsync(cancellationToken);

        public ValueTask LockSchemaAsync(CancellationToken cancellationToken = default) =>
            session.LockSchemaAsync(cancellationToken);

        public ValueTask CommitAsync(CancellationToken cancellationToken = default) =>
            session.CommitAsync(cancellationToken);

        public ValueTask RollbackAsync(CancellationToken cancellationToken = default) =>
            session.RollbackAsync(cancellationToken);

        public IAsyncEnumerable<TRow> QueryAsync<TRow>(
            PreparedStatement statement,
            RowMaterializer<TRow> materialize,
            CancellationToken cancellationToken = default
        ) => session.QueryAsync(statement, materialize, cancellationToken);

        public ValueTask<int> ExecuteAsync(
            PreparedStatement statement,
            CancellationToken cancellationToken = default
        )
        {
            statements.Add(statement);

            return session.ExecuteAsync(statement, cancellationToken);
        }

        public ValueTask DisposeAsync() => session.DisposeAsync();
    }
}
