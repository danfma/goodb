using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A data source that hands everything to a real one and keeps the statements it was asked to execute.</summary>
internal sealed class ReceivedStatements(IDataSource dataSource) : IDataSource
{
    private readonly List<PreparedStatement> _statements = [];

    public IReadOnlyList<PreparedStatement> Statements => _statements;

    public async ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default) =>
        new Session(await dataSource.OpenAsync(cancellationToken), _statements);

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();

    private sealed class Session(IDbSession session, List<PreparedStatement> statements)
        : IDbSession
    {
        public DialectId Dialect => session.Dialect;

        public ValueTask BeginAsync(CancellationToken cancellationToken = default) =>
            session.BeginAsync(cancellationToken);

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
