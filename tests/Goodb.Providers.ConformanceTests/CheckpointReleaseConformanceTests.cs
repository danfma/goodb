using System.Data.Common;
using System.Text;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Atomics;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A checkpoint on PostgreSQL (070): its commit sends <c>RELEASE SAVEPOINT</c> at once, and what follows finds no
/// savepoint of it left.
/// </summary>
public sealed class CheckpointReleaseConformanceTests
{
    [Test]
    public async Task The_release_of_a_checkpoint_has_a_round_trip_of_its_own()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Labels().ToListAsync();
        await using var transaction = await session.BeginTransactionAsync();
        await session.AddEntry(new Label("opens"));

        relay.CountTrips();
        await using var checkpoint = await session.BeginCheckpointAsync();
        await session.AddEntry(new Label("inside"));
        var statement = relay.Trips;

        relay.CountTrips();
        await checkpoint.CommitAsync();
        var release = relay.Trips;

        relay.CountTrips();
        await transaction.CommitAsync();
        var commit = relay.Trips;

        // SAVEPOINT travels with the statement. RELEASE does not wait for the COMMIT.
        await Assert.That((statement, release, commit)).IsEqualTo((1, 1, 1));
    }

    [Test]
    public async Task A_statement_that_fails_after_a_checkpoint_keeps_nothing_of_the_transaction()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await SeedAsync(harness, "taken");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.CheckpointAlone(new Label("first"), new Label("second"));

            await Assert
                .That(async () => await session.AddEntry(new Label("taken")))
                .Throws<DbException>();

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("taken");
    }

    [Test]
    public async Task A_second_checkpoint_that_fails_keeps_the_first_one()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await SeedAsync(harness, "taken");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.CheckpointAlone(new Label("first-a"), new Label("first-b"));

            await Assert
                .That(async () =>
                    await session.CheckpointAlone(new Label("second-a"), new Label("taken"))
                )
                .Throws<DbException>();

            await session.AddEntry(new Label("after"));
            await transaction.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,first-a,first-b,taken");
    }

    // Npgsql refuses the parameter before it sends anything, so the SAVEPOINT that was to travel with the statement
    // is not at the server either. The rollback of the checkpoint must still succeed.
    [Test]
    public async Task A_first_statement_that_is_never_sent_leaves_the_transaction_usable()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddEntry(new Label("before"));

            await using (var checkpoint = await session.BeginCheckpointAsync())
            {
                await UnencodableText.IsRefusedAsync<EncoderFallbackException>(async () =>
                    await session.AddEntry(new Label("lone-\ud800"))
                );

                await checkpoint.RollbackAsync();
            }

            await session.AddEntry(new Label("after"));
            await transaction.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,before");
    }

    [Test]
    [Arguments(true, "after,inner,outer,root")]
    [Arguments(false, "after,root")]
    public async Task The_outer_checkpoint_decides_what_a_committed_inner_one_wrote(
        bool commitsTheOuter,
        string expected
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddEntry(new Label("root"));

            await using (var outer = await session.BeginCheckpointAsync())
            {
                await session.AddEntry(new Label("outer"));

                await using (var inner = await session.BeginCheckpointAsync())
                {
                    await session.AddEntry(new Label("inner"));
                    await inner.CommitAsync();
                }

                await EndAsync(outer, commitsTheOuter);
            }

            await session.AddEntry(new Label("after"));
            await transaction.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo(expected);
    }

    // The RELEASE of the outer checkpoint removed the savepoint of the inner one too.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task An_inner_checkpoint_cannot_end_after_the_outer_one_was_committed(
        bool commitsTheInner
    )
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            var outer = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("outer"));
            var inner = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("inner"));
            await outer.CommitAsync();

            var failure = await Assert
                .That(async () => await EndAsync(inner, commitsTheInner))
                .Throws<PostgresException>();

            await Assert.That(failure!.SqlState).IsEqualTo("3B001");

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    [Test]
    public async Task Disposing_the_session_drops_what_a_committed_checkpoint_wrote()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");

        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            _ = await session.BeginTransactionAsync();
            await session.CheckpointAlone(new Label("lost-a"), new Label("lost-b"));
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    [Test]
    public async Task A_checkpoint_is_neither_set_nor_committed_while_rows_are_read()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await SeedAsync(harness, "row-a");
        await SeedAsync(harness, "row-b");
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await using var checkpoint = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("inside"));

            await using (var rows = session.Labels().GetAsyncEnumerator())
            {
                await Assert.That(await rows.MoveNextAsync()).IsTrue();

                await Assert
                    .That(async () => await session.BeginCheckpointAsync())
                    .Throws<NpgsqlOperationInProgressException>();

                await Assert
                    .That(async () => await checkpoint.CommitAsync())
                    .Throws<NpgsqlOperationInProgressException>();
            }

            // The refused commit counts as a failed call inside the checkpoint: it can only be undone.
            await Assert
                .That(async () => await checkpoint.CommitAsync())
                .Throws<InvalidOperationException>();

            await checkpoint.RollbackAsync();
            await session.AddEntry(new Label("after"));
            await transaction.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("after,row-a,row-b");
    }

    // Why a RELEASE cannot wait for the next statement over a connection of the application (051): code outside Goodb
    // may use savepoints of its own, fail, or never call Goodb again. A RELEASE left for later could then meet a
    // savepoint that is gone (3B001) and lose the transaction.
    [Test]
    public async Task A_committed_checkpoint_leaves_no_savepoint_in_the_application_transaction()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var caller = await Caller.ConnectAsync(harness, "postgres");
        await caller.BeginAsync();

        await using (var session = caller.Session())
        {
            await using var unit = await session.JoinOrBeginTransactionAsync();

            // Goodb numbers its savepoints per connection: the unit has the first one.
            await using (var open = await session.BeginCheckpointAsync())
            {
                await session.AddEntry(new Label("undone"));

                // A control: this is the name of the savepoint of an open checkpoint, or PostgreSQL would refuse it.
                await caller.ExecuteAsync("ROLLBACK TO SAVEPOINT goodb_unit_2");
                await open.RollbackAsync();
            }

            // The next checkpoint has the next number.
            await using var committed = await session.BeginCheckpointAsync();
            await session.AddEntry(new Label("kept"));
            await committed.CommitAsync();

            await caller.ExecuteAsync("SAVEPOINT probe");

            var failure = await Assert
                .That(async () => await caller.ExecuteAsync("RELEASE SAVEPOINT goodb_unit_3"))
                .Throws<PostgresException>();

            await Assert.That(failure!.SqlState).IsEqualTo("3B001");
            await caller.ExecuteAsync("ROLLBACK TO SAVEPOINT probe");
            await unit.CommitAsync();
        }

        await caller.CommitAsync();
        await Assert.That(await KeptAsync(harness)).IsEqualTo("kept");
    }

    private static ValueTask EndAsync(ISessionTransaction checkpoint, bool commits) =>
        commits ? checkpoint.CommitAsync() : checkpoint.RollbackAsync();

    private static async Task SeedAsync(ProviderHarness harness, string label)
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddEntry(new Label(label));
    }

    private static async Task<string> KeptAsync(ProviderHarness harness)
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        var labels = await session.Labels().ToListAsync();

        return string.Join(",", labels.Select(x => x.Label.Text).Order(StringComparer.Ordinal));
    }
}
