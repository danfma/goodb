using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 027: the token that stops a baseline is not the one that rolls it back, so a refusal that was reached
/// before the token stopped is still what the caller gets.
/// </summary>
public sealed class CancelledBaselineConformanceTests
{
    [Test]
    public async Task A_baseline_cancelled_after_its_refusal_still_says_why_and_leaves_nothing()
    {
        await using var database = await MigratedDatabase.CreateAsync();

        database.Capture(
            new(
                1,
                ["app"],
                [
                    new TableSnapshot(
                        "app",
                        "member",
                        [new ColumnSnapshot("id", "Int", false, false, null)],
                        []
                    ),
                ]
            )
        );

        using var cancellation = new CancellationTokenSource();

        await using var dataSource = new CancelledAtRollback(
            GoodbPostgres.CreateDataSource(database.ConnectionString),
            cancellation
        );

        var result = await MigrationRunner.BaselineAsync(
            dataSource,
            database.MigrationsDirectory,
            cancellation.Token
        );

        await Assert.That(cancellation.IsCancellationRequested).IsTrue();
        await Assert.That(result.Refusal).Contains("the database does not have");

        await Assert
            .That(
                await database.QueryAsync(
                    "SELECT coalesce(to_regclass('goodb_migration_history')::text, '')"
                )
            )
            .IsEquivalentTo([""]);
    }

    // The real database, with a token that is cancelled just as the rollback is asked for.
    private sealed class CancelledAtRollback(IDataSource real, CancellationTokenSource cancellation)
        : IDataSource
    {
        public async ValueTask<IDbSession> OpenAsync(
            CancellationToken cancellationToken = default
        ) => new Session(await real.OpenAsync(cancellationToken), cancellation);

        public ValueTask DisposeAsync() => real.DisposeAsync();

        private sealed class Session(IDbSession real, CancellationTokenSource cancellation)
            : IDbSession
        {
            public DialectId Dialect => real.Dialect;

            public ValueTask BeginAsync(CancellationToken cancellationToken = default) =>
                real.BeginAsync(cancellationToken);

            public ValueTask LockSchemaAsync(CancellationToken cancellationToken = default) =>
                real.LockSchemaAsync(cancellationToken);

            public ValueTask CommitAsync(CancellationToken cancellationToken = default) =>
                real.CommitAsync(cancellationToken);

            public async ValueTask RollbackAsync(CancellationToken cancellationToken = default)
            {
                await cancellation.CancelAsync();
                await real.RollbackAsync(cancellationToken);
            }

            public IAsyncEnumerable<TRow> QueryAsync<TRow>(
                PreparedStatement statement,
                RowMaterializer<TRow> materialize,
                CancellationToken cancellationToken = default
            ) => real.QueryAsync(statement, materialize, cancellationToken);

            public ValueTask<int> ExecuteAsync(
                PreparedStatement statement,
                CancellationToken cancellationToken = default
            ) => real.ExecuteAsync(statement, cancellationToken);

            public ValueTask DisposeAsync() => real.DisposeAsync();
        }
    }
}
