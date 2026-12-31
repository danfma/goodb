using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.CheckedAt;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A foreign key that is checked at the end of the transaction (097), <c>@checked_at(commit)</c>: what it allows, and
/// where its failure comes and what it leaves, on both databases.
/// </summary>
public sealed class CheckedAtConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_rows_that_point_at_each_other_are_written_and_deleted_in_one_transaction(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddTeam(1, "Reds", 10);
            await session.AddPlayer(10, 1);
            await transaction.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("1>10 10>1");

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.RemovePlayer(10);
            await session.RemoveTeam(1);
            await transaction.CommitAsync();
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_commit_that_fails_ends_the_transaction_and_keeps_nothing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await session.AddTeam(1, "Reds", 10);

        var failure = await FailureOf(() => transaction.CommitAsync());

        await AssertForeignKeyAsync(failure, provider);

        await Assert
            .That(async () => await transaction.CommitAsync())
            .Throws<InvalidOperationException>()
            .WithMessageMatching("*already completed*");

        await Assert.That(await KeptAsync(harness)).IsEqualTo("");

        // The session is in no transaction: what it writes next commits by itself, and another one may begin.
        await using (var next = await session.BeginTransactionAsync())
        {
            await session.AddTeam(2, "Blues", 20);
            await session.AddPlayer(20, 2);
            await next.CommitAsync();
        }

        await session.AddPlayer(21, 2);

        await Assert.That(await KeptAsync(harness)).IsEqualTo("2>20 20>2,21>2");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_commit_that_fails_holds_no_other_session_back(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await FoundAsync(harness);

        await using var failed = await harness.Factory.OpenSessionAsync();
        await using var transaction = await failed.BeginTransactionAsync();
        await failed.AddTeam(3, "Greens", 30);
        await FailureOf(() => transaction.CommitAsync());

        // The first session is still open: a transaction that it left behind would keep the lock of SQLite.
        await using var other = await harness.Factory.OpenSessionAsync();
        await other.AddPlayer(11, 1);

        await Assert.That(await KeptAsync(harness)).IsEqualTo("1>10 10>1,11>1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Without_a_transaction_the_statement_fails_and_the_session_goes_on(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await FoundAsync(harness);
        await using var session = await harness.Factory.OpenSessionAsync();

        var counted = await FailureOf(async () => await session.AddTeam(3, "Greens", 30));
        var returned = await FailureOf(async () => await session.AddTeamReturning(3, "Greens", 30));
        var deleted = await FailureOf(async () => await session.RemovePlayer(10));

        await AssertForeignKeyAsync(counted, provider);
        await AssertForeignKeyAsync(returned, provider);
        await AssertForeignKeyAsync(deleted, provider);

        await session.AddPlayer(11, 1);

        await Assert.That(await KeptAsync(harness)).IsEqualTo("1>10 10>1,11>1");
    }

    // Its statements go to PostgreSQL in a batch with the values, whose end is the commit.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_statement_of_a_session_with_values_fails_too(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await FoundAsync(harness);

        await using var session = await harness.Factory.OpenSessionAsync(
            new CheckedAtSessionValues { Tenant = 1 }
        );

        var counted = await FailureOf(async () => await session.AddTeam(3, "Greens", 30));
        var returned = await FailureOf(async () => await session.AddTeamReturning(3, "Greens", 30));
        var block = await FailureOf(async () => await session.FoundTeam(3, "Greens", 99, 30));

        await AssertForeignKeyAsync(counted, provider);
        await AssertForeignKeyAsync(returned, provider);
        await AssertForeignKeyAsync(block, provider);

        await session.AddPlayer(11, 1);

        await Assert.That(await KeptAsync(harness)).IsEqualTo("1>10 10>1,11>1");
    }

    [Test]
    [Arguments("postgres", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    [Arguments("sqlite", true)]
    public async Task A_statement_that_gives_rows_fails_after_the_last_one(
        string provider,
        bool hasValues
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await FoundAsync(harness);

        await using var session = hasValues
            ? await harness.Factory.OpenSessionAsync(new CheckedAtSessionValues { Tenant = 1 })
            : await harness.Factory.OpenSessionAsync();

        await session.AddBadge(100, 10, 1);
        await session.AddBadge(101, 10, 1);

        var failure = await FailureOf(async () => await session.HandBadges(9));
        await AssertForeignKeyAsync(failure, provider);

        var badges = await session.Badges();

        await Assert.That(badges.Select(x => x.Sponsor?.Id)).IsEquivalentTo([1, (int?)1]);
    }

    // It starts with WITH, so on SQLite it is streamed as a read, without a transaction of its own. Whoever stops at a row
    // ends it in the disposal of the reader: both drivers have to tell the failure of the key there, or the caller would
    // take the write for one that was kept.
    [Test]
    [Arguments("postgres", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    [Arguments("sqlite", true)]
    public async Task A_bounded_update_whose_rows_are_not_all_read_tells_that_nothing_was_kept(
        string provider,
        bool hasValues
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await FoundAsync(harness);

        await using var session = hasValues
            ? await harness.Factory.OpenSessionAsync(new CheckedAtSessionValues { Tenant = 1 })
            : await harness.Factory.OpenSessionAsync();

        await session.AddBadge(100, 10, 1);
        await session.AddBadge(101, 10, 1);

        var one = QueryCapture.Of(session, x => x.HandFirstBadge(9));
        var several = QueryCapture.Of(session, x => x.HandFirstBadges(9, 2));

        var listed = await FailureOf(async () => await session.HandFirstBadge(9));
        var single = await FailureOf(async () => await session.QuerySingleOrDefaultAsync(one));
        var left = await FailureOf(async () => await FirstOf(session.QueryAsync(several)));

        await AssertForeignKeyAsync(listed, provider);
        await AssertForeignKeyAsync(single, provider);
        await AssertForeignKeyAsync(left, provider);

        var badges = await session.Badges();

        await Assert.That(badges.Select(x => x.Sponsor?.Id)).IsEquivalentTo([1, (int?)1]);

        // One that the key allows is kept, whether all its rows are read or not.
        await session.FoundTeam(9, "Greens", 90, 90);
        await FirstOf(session.QueryAsync(several));

        await using var other = await harness.Factory.OpenSessionAsync();
        var kept = await other.Badges();

        await Assert.That(kept.Select(x => x.Sponsor?.Id)).IsEquivalentTo([9, (int?)9]);
    }

    // Two commands are one transaction only where something says so: PostgreSQL gets these in one batch, by chance.
    [Test]
    public async Task Two_commands_without_a_block_are_two_transactions_on_SQLite()
    {
        await using var harness = await ProviderHarness.CreateAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();

        var failure = await FailureOf(async () =>
            await session.FoundTeamInTwoCommands(1, "Reds", 10, 10)
        );

        await AssertForeignKeyAsync(failure, "sqlite");
        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_atomic_block_writes_both_rows_or_none(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.FoundTeam(1, "Reds", 10, 10);
        await session.FoundTeamReadingBack(2, "Blues", 20, 20);

        await Assert.That(await KeptAsync(harness)).IsEqualTo("1>10,2>20 10>1,20>2");

        var together = await FailureOf(async () => await session.FoundTeam(3, "Greens", 99, 30));

        var apart = await FailureOf(async () =>
            await session.FoundTeamReadingBack(3, "Greens", 99, 30)
        );

        await AssertForeignKeyAsync(together, provider);
        await AssertForeignKeyAsync(apart, provider);

        await session.AddPlayer(11, 1);

        await Assert.That(await KeptAsync(harness)).IsEqualTo("1>10,2>20 10>1,11>1,20>2");
    }

    // The block is part of the transaction, so that what it leaves to be checked is checked with it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_atomic_block_in_a_transaction_is_checked_at_its_commit(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.FoundTeam(1, "Reds", 99, 10);
            await session.AddPlayer(99, 1);
            await transaction.CommitAsync();
        }

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.FoundTeam(2, "Blues", 98, 20);
            var failure = await FailureOf(() => transaction.CommitAsync());
            await AssertForeignKeyAsync(failure, provider);
        }

        await Assert.That(await KeptAsync(harness)).IsEqualTo("1>99 10>1,99>1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_checkpoint_that_is_undone_takes_what_it_left_to_be_checked(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await FoundAsync(harness);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await using (var checkpoint = await session.BeginCheckpointAsync())
        {
            await session.AddTeam(3, "Greens", 30);
        }

        await session.AddPlayer(11, 1);
        await transaction.CommitAsync();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("1>10 10>1,11>1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task On_a_connection_of_the_application_a_commit_that_fails_leaves_no_transaction(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);

        await using (var session = caller.Session())
        {
            await using var transaction = await session.BeginTransactionAsync();
            await session.AddTeam(1, "Reds", 10);
            await FailureOf(() => transaction.CommitAsync());
            await FailureOf(async () => await session.AddTeam(1, "Reds", 10));
        }

        // What the application writes now is in no transaction that somebody forgot.
        await caller.NoteAsync("after");

        await Assert.That(await Caller.NotesAsync(harness)).IsEquivalentTo(["after"]);
        await Assert.That(await KeptAsync(harness)).IsEqualTo("");
    }

    // The transaction is of the application, and so is its commit: on SQLite it is still open after one that fails.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task In_a_transaction_of_the_application_its_own_commit_fails(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var caller = await Caller.ConnectAsync(harness, provider);
        await caller.BeginAsync();

        await using (var session = caller.Session())
        {
            await session.FoundTeam(1, "Reds", 99, 10);
        }

        var failure = await FailureOf(async () => await caller.Transaction!.CommitAsync());
        await AssertForeignKeyAsync(failure, provider);

        if (provider == "sqlite")
        {
            await caller.ExecuteAsync("INSERT INTO \"checked_at.player\" VALUES (99, 1)");
            await caller.CommitAsync();
        }

        await Assert
            .That(await KeptAsync(harness))
            .IsEqualTo(provider == "sqlite" ? "1>99 10>1,99>1" : "");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_delete_rule_acts_at_once_and_the_check_waits(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await FoundAsync(harness);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.FoundTeam(2, "Blues", 20, 20);
        await session.AddBadge(100, 10, 2);

        await using var transaction = await session.BeginTransactionAsync();
        await session.RemovePlayer(20);
        await session.RemoveTeam(2);
        var badges = await session.Badges();

        await Assert.That(badges.Single().Sponsor).IsNull();

        await session.RemovePlayer(10);
        await session.RemoveBadge(100);
        await session.AddPlayer(10, 1);
        await transaction.CommitAsync();

        await Assert.That(await KeptAsync(harness)).IsEqualTo("1>10 10>1");
    }

    private static async Task FoundAsync(ProviderHarness harness)
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.FoundTeam(1, "Reds", 10, 10);
    }

    private static async Task<string> KeptAsync(ProviderHarness harness)
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        var teams = await session.Teams();
        var players = await session.Players();

        return (
            string.Join(",", teams.Select(x => $"{x.Id}>{x.Captain.Id}"))
            + " "
            + string.Join(",", players.Select(x => $"{x.Id}>{x.Team.Id}"))
        ).Trim();
    }

    private static async Task<DbException> FailureOf(Func<ValueTask> call)
    {
        var failure = await Assert.That(async () => await call()).Throws<DbException>();

        return failure!;
    }

    private static async ValueTask<TRow> FirstOf<TRow>(IAsyncEnumerable<TRow> rows)
    {
        await foreach (var row in rows)
        {
            return row;
        }

        throw new InvalidOperationException("The statement gave no row.");
    }

    private static async Task AssertForeignKeyAsync(DbException failure, string provider)
    {
        if (provider == "postgres")
        {
            await Assert.That(failure.SqlState).IsEqualTo("23503");
        }
        else
        {
            await Assert.That(((SqliteException)failure).SqliteExtendedErrorCode).IsEqualTo(787);
        }
    }
}
