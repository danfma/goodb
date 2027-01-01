using System.Collections.Generic;
using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The sessions of a real database, whose connection <paramref name="end"/> ends when a commit is asked for, with a
/// statement that meets it first: the commit then comes to a connection that already fell.
/// </summary>
internal sealed class FallingBeforeCommitDataSource(
    AppliedDatabase database,
    Func<AppliedDatabase, IDbSession, Task> end
) : IDataSource
{
    public async ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default) =>
        new FallingSession(
            await database.DataSource.OpenAsync(cancellationToken),
            x => end(database, x)
        );

    public async ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<SessionSetting> settings,
        CancellationToken cancellationToken = default
    ) =>
        new FallingSession(
            await database.DataSource.OpenAsync(settings, cancellationToken),
            x => end(database, x)
        );

    // The database owns the sessions and their source.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class FallingSession(IDbSession session, Func<IDbSession, Task> end) : IDbSession
    {
        public DialectId Dialect => session.Dialect;

        public bool HoldsPolicies => session.HoldsPolicies;

        public bool InCallersTransaction => session.InCallersTransaction;

        public bool CommitsBatchAsOne => session.CommitsBatchAsOne;

        public ValueTask ExecuteBatchAsync(
            IReadOnlyList<BatchedStatement> statements,
            CancellationToken cancellationToken = default
        ) => session.ExecuteBatchAsync(statements, cancellationToken);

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

        public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
        {
            await end(session);

            try
            {
                await session.ExecuteAsync(
                    new AdmittedStatement(new SqlStatement("SELECT 1")),
                    cancellationToken
                );
            }
            catch (DbException)
            {
                // The connection is known to have fallen from here on.
            }

            await session.CommitAsync(cancellationToken);
        }

        public ValueTask RollbackAsync(CancellationToken cancellationToken = default) =>
            session.RollbackAsync(cancellationToken);

        public ValueTask<int> ExecuteAsync(
            AdmittedStatement statement,
            CancellationToken cancellationToken = default
        ) => session.ExecuteAsync(statement, cancellationToken);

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

        public ValueTask DisposeAsync() => session.DisposeAsync();
    }
}
