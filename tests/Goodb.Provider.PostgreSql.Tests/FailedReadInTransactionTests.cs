using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql.Tests.Schema.Catalog;
using Npgsql;
using Testcontainers.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Provider.PostgreSql.Tests;

/// <summary>
/// PostgreSQL aborts a transaction when a read inside it fails, answers the later COMMIT with a rollback, and the
/// driver reports success (017 FR-006). The session has to notice every such failure, whenever it surfaces.
/// </summary>
public sealed class FailedReadInTransactionTests
{
    // The first row arrives before the division by zero that ends the statement.
    private static readonly CompiledQuery<int> FailsAfterTheFirstRow = new(
        new PreparedStatement("SELECT 1 / (100000 - n) FROM generate_series(1, 100000) n"),
        static reader => reader.GetValue<int>(0)
    );

    [Test]
    public async Task Failure_after_the_first_row_forbids_the_commit()
    {
        await AssertCommitIsForbidden(
            async (session, begin) =>
            {
                await begin();
                await session.QuerySingleOrDefaultAsync(FailsAfterTheFirstRow);
            }
        );
    }

    [Test]
    public async Task Failure_of_a_query_created_before_the_transaction_forbids_the_commit()
    {
        await AssertCommitIsForbidden(
            async (session, begin) =>
            {
                var rows = session.QueryAsync(FailsAfterTheFirstRow);
                await begin();

                await foreach (var _ in rows) { }
            }
        );
    }

    private static async Task AssertCommitIsForbidden(Func<ISession, Func<Task>, Task> failingRead)
    {
        await using var postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await postgres.StartAsync();
        var connectionString = postgres.GetConnectionString();
        await GoodbPostgres.EnsureCreatedAsync(connectionString);
        await using var factory = GoodbPostgres.CreateSessionFactory(connectionString);
        await using var session = await factory.OpenSessionAsync();
        ISessionTransaction? transaction = null;

        await Assert
            .That(async () =>
                await failingRead(
                    session,
                    async () =>
                    {
                        transaction = await session.BeginTransactionAsync();
                        await session.CreateWidget(Guid.NewGuid(), "would be lost", 1);
                    }
                )
            )
            .Throws<PostgresException>();

        await Assert
            .That(async () => await transaction!.CommitAsync())
            .Throws<InvalidOperationException>();
    }
}
