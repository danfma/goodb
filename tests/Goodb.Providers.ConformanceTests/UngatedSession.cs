using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A driver session that sends the statements of Goodb without what Goodb holds them to, so that what PostgreSQL itself
/// does with them is seen (069).
/// </summary>
internal sealed class UngatedSession(IDbSession session) : IDbSession
{
    public DialectId Dialect => session.Dialect;

    public bool HoldsPolicies => session.HoldsPolicies;

    public bool InCallersTransaction => session.InCallersTransaction;

    // One after the other, so that each goes through this session.
    public bool CommitsBatchAsOne => false;

    public ValueTask BeginAsync(CancellationToken cancellationToken = default) =>
        session.BeginAsync(cancellationToken);

    public ValueTask BeginAsync(
        SessionTransactionOptions options,
        CancellationToken cancellationToken = default
    ) => session.BeginAsync(options, cancellationToken);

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
    ) => session.QueryAsync(Bare(statement), materialize, cancellationToken);

    public ValueTask<IReadOnlyList<TRow>> QueryListAsync<TRow>(
        AdmittedStatement statement,
        RowMaterializer<TRow> materialize,
        CancellationToken cancellationToken = default
    ) => session.QueryListAsync(Bare(statement), materialize, cancellationToken);

    public ValueTask<int> ExecuteAsync(
        AdmittedStatement statement,
        CancellationToken cancellationToken = default
    ) => session.ExecuteAsync(Bare(statement), cancellationToken);

    public ValueTask ExecuteBatchAsync(
        IReadOnlyList<BatchedStatement> statements,
        CancellationToken cancellationToken = default
    ) => StatementsInTurn.ExecuteAsync(this, statements, cancellationToken);

    public ValueTask DisposeAsync() => session.DisposeAsync();

    private static AdmittedStatement Bare(AdmittedStatement statement) =>
        new(new SqlStatement(statement.Prepared.Sql, statement.Prepared.BindParameters));
}
