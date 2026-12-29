using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A second call on a PostgreSQL transaction while its commit waits is refused by the driver. The commit goes on, so
/// the transaction stays what it is: it ends when the commit says how.
/// </summary>
[Arguments(false)]
[Arguments(true)]
public sealed class CommitInFlightConformanceTests(bool logged)
{
    // A trigger that runs at the commit waits for this lock, which another connection holds.
    private const int Gate = 7;

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Refused_rollback_leaves_the_transaction_to_the_commit(bool commitFails)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres", logged);
        await using var gate = await HoldCommitsAsync(harness, commitFails);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var id = Guid.NewGuid();
        await session.CreateWidget(id, "waiting", 1);
        var committing = transaction.CommitAsync().AsTask();
        await WaitUntilHeldAsync(harness);

        await Assert
            .That(async () => await transaction.RollbackAsync())
            .Throws<NpgsqlOperationInProgressException>();

        // Nothing has ended: the driver refuses again, and the session still has this transaction.
        await Assert
            .That(async () => await transaction.RollbackAsync())
            .Throws<NpgsqlOperationInProgressException>();

        await Assert
            .That(async () => await session.BeginTransactionAsync())
            .Throws<InvalidOperationException>()
            .WithMessageContaining("already has an active transaction");

        await gate.OpenAsync();
        await AssertEndedAsync(harness, session, transaction, committing, id, commitFails);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Refused_second_commit_leaves_the_transaction_to_the_first(bool commitFails)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres", logged);
        await using var gate = await HoldCommitsAsync(harness, commitFails);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var id = Guid.NewGuid();
        await session.CreateWidget(id, "waiting", 1);
        var committing = transaction.CommitAsync().AsTask();
        await WaitUntilHeldAsync(harness);

        await Assert
            .That(async () => await transaction.CommitAsync())
            .Throws<InvalidOperationException>();

        await Assert
            .That(async () => await transaction.RollbackAsync())
            .Throws<NpgsqlOperationInProgressException>();

        await gate.OpenAsync();
        await AssertEndedAsync(harness, session, transaction, committing, id, commitFails);
    }

    // The port itself, which whoever opens one from the data source calls with no session transaction in front.
    [Test]
    public async Task Refused_second_commit_leaves_the_port_its_transaction()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres", logged);
        await using var gate = await HoldCommitsAsync(harness, commitFails: false);

        await using var dataSource = GoodbPostgres.CreateDataSource(
            harness.ConnectionString,
            RecordedLog.PostgreSqlWhen(logged)
        );

        await using var db = await dataSource.OpenAsync();
        await db.BeginAsync();
        var id = Guid.NewGuid();

        await db.ExecuteAsync(
            new AdmittedStatement(
                new($"INSERT INTO catalog.widget (id, name, quantity) VALUES ('{id}', 'port', 1)")
            )
        );

        var committing = db.CommitAsync().AsTask();
        await WaitUntilHeldAsync(harness);

        await Assert.That(async () => await db.CommitAsync()).Throws<InvalidOperationException>();

        await Assert
            .That(async () => await db.RollbackAsync())
            .Throws<NpgsqlOperationInProgressException>();

        await gate.OpenAsync();
        await committing;
        await using var reader = await harness.Factory.OpenSessionAsync();
        await Assert.That(await reader.GetAsync(new WidgetKey(id))).IsNotNull();
    }

    // Whoever gives up on the answer and disposes the session does not take the connection out of the pool, which has
    // only that one here.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Disposing_the_session_leaves_the_connection_to_the_commit(bool commitFails)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres", logged);
        await using var gate = await HoldCommitsAsync(harness, commitFails);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            harness.ConnectionString + ";Maximum Pool Size=1;Timeout=5",
            RecordedLog.PostgreSqlWhen(logged)
        );

        var session = await factory.OpenSessionAsync();
        var transaction = await session.BeginTransactionAsync();
        var id = Guid.NewGuid();
        await session.CreateWidget(id, "waiting", 1);
        var committing = transaction.CommitAsync().AsTask();
        await WaitUntilHeldAsync(harness);

        await session.DisposeAsync();
        await session.DisposeAsync();
        await gate.OpenAsync();
        await AssertOutcomeAsync(committing, commitFails);

        await using var next = await factory.OpenSessionAsync();
        await Assert.That(await next.GetAsync(new WidgetKey(id)) is null).IsEqualTo(commitFails);
    }

    // No commit is going on here, so dropping the transaction does undo it, and the session is out of it.
    [Test]
    public async Task Rollback_refused_during_a_query_discards_the_transaction()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres", logged);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var (inside, after) = (Guid.NewGuid(), Guid.NewGuid());
        await session.CreateWidget(inside, "inside", 1);

        await using var rows = session.WidgetsByName("inside").GetAsyncEnumerator();
        await Assert.That(await rows.MoveNextAsync()).IsTrue();

        await Assert
            .That(async () => await transaction.RollbackAsync())
            .Throws<NpgsqlOperationInProgressException>();

        await session.CreateWidget(after, "after", 2);
        await using var reader = await harness.Factory.OpenSessionAsync();
        await Assert.That(await reader.GetAsync(new WidgetKey(inside))).IsNull();
        await Assert.That(await reader.GetAsync(new WidgetKey(after))).IsNotNull();
    }

    // The database committed, or rolled back because the commit failed: the session says the same, and goes on.
    private static async Task AssertEndedAsync(
        ProviderHarness harness,
        ISession session,
        ISessionTransaction transaction,
        Task committing,
        Guid id,
        bool commitFails
    )
    {
        await AssertOutcomeAsync(committing, commitFails);

        await Assert
            .That(async () => await transaction.RollbackAsync())
            .Throws<InvalidOperationException>()
            .WithMessageContaining("already completed");

        await using var reader = await harness.Factory.OpenSessionAsync();
        await Assert.That(await reader.GetAsync(new WidgetKey(id)) is null).IsEqualTo(commitFails);

        // What the session writes now is in a transaction of its own, or in one it began.
        await using (await session.BeginTransactionAsync()) { }

        await harness.ExecuteAsync("DROP TRIGGER hold_widget ON catalog.widget;");
        var after = Guid.NewGuid();
        await session.CreateWidget(after, "after", 2);
        await Assert.That(await reader.GetAsync(new WidgetKey(after))).IsNotNull();
    }

    private static async Task AssertOutcomeAsync(Task committing, bool commitFails)
    {
        if (commitFails)
        {
            await Assert.That(async () => await committing).Throws<PostgresException>();
        }
        else
        {
            await committing;
        }
    }

    private static async Task<CommitGate> HoldCommitsAsync(
        ProviderHarness harness,
        bool commitFails
    )
    {
        var then = commitFails ? "RAISE EXCEPTION 'refused at commit';" : string.Empty;

        await harness.ExecuteAsync(
            $"""
            CREATE FUNCTION hold() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN PERFORM pg_advisory_xact_lock({Gate}); {then} RETURN NULL; END $$;
            CREATE CONSTRAINT TRIGGER hold_widget AFTER INSERT ON catalog.widget
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION hold();
            """
        );

        var holder = new NpgsqlConnection(harness.ConnectionString);
        await holder.OpenAsync();
        await ExecuteAsync(holder, $"SELECT pg_advisory_lock({Gate})");

        return new CommitGate(holder);
    }

    private static async Task WaitUntilHeldAsync(ProviderHarness harness)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        while (
            (
                await harness.RowsAsync(
                    "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted "
                        + "AND database = (SELECT oid FROM pg_database WHERE datname = current_database())"
                )
            ).Single() == "0"
        )
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), patience.Token);
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class CommitGate(NpgsqlConnection holder) : IAsyncDisposable
    {
        public Task OpenAsync() => ExecuteAsync(holder, $"SELECT pg_advisory_unlock({Gate})");

        public ValueTask DisposeAsync() => holder.DisposeAsync();
    }
}
