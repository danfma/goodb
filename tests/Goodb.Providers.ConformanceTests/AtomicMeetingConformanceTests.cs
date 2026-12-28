using System.Linq;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Roster;
using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Blocks <c>atomic</c> (070) with inserts from a list (055), and beside queries of several results (056).
/// </summary>
public sealed class AtomicMeetingConformanceTests
{
    private static readonly VenueKey Hall = new(1, 10);

    private static readonly DateOnly Day = new(2026, 5, 1);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Lists_before_the_last_command_of_a_block_are_written(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.OpenVenueInTurns(1, 1, "a", [Shift(1), Shift(2)], [Shift(3)], "opened");
        await session.OpenVenueInTurns(1, 2, "b", [], [Shift(4)], "opened again");

        await Assert.That(await ShiftsAsync(session)).IsEqualTo("1,2,3,4");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_refused_list_undoes_its_block(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () =>
                await session.OpenVenueInTurns(1, 1, "a", [Shift(1)], [Shift(1)], "opened")
            )
            .Throws<System.Data.Common.DbException>();

        await Assert.That(await ShiftsAsync(session)).IsEqualTo("");
        await Assert.That(await session.AddVenue(1, 1, "free again")).IsNotNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_null_item_of_a_list_before_the_last_is_refused_before_anything_is_written(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(1, 10, "hall");

        await Assert
            .That(async () =>
                await session.AddShiftsBetweenBlocks(1, Hall, "first", [Shift(1), null!], "last")
            )
            .Throws<ArgumentNullException>();

        // The step of the first block would stand in the way.
        await session.AddShiftsBetweenBlocks(1, Hall, "first", [Shift(1)], "last");

        await Assert.That(await ShiftsAsync(session)).IsEqualTo("1");
    }

    [Test]
    public async Task The_round_trips_of_lists_in_a_block_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Shifts().ToListAsync();

        // The venue and both lists with BEGIN, COMMIT, and the step outside of the block.
        relay.CountTrips();
        await session.OpenVenueInTurns(1, 1, "a", [Shift(1)], [Shift(2)], "opened");

        await Assert.That(relay.Trips).IsEqualTo(3);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_of_several_results_reads_what_a_block_wrote_before_the_commit(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCustomer(1, "Ada", 100);

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddTwoOrders(1, 1, 2, 25, Day);
            var page = await session.OrdersPage(1, offset: 0);

            await Assert.That((page.Total, page.Items.Count)).IsEqualTo((2, 2));
        }

        await Assert.That((await session.OrdersPage(1, offset: 0)).Total).IsEqualTo(0);
    }

    [Test]
    public async Task A_query_of_several_results_beside_a_batch_is_one_round_trip()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.AddCustomer(1, "Ada", 100);

        relay.CountTrips();
        await session.AddTwoOrdersWithoutABlock(1, 1, 2, 25, Day);
        var page = await session.OrdersPage(1, offset: 0);

        await Assert.That((page.Total, relay.Trips)).IsEqualTo((2, 2));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_with_returning_reads_all_rows_in_atomic_in_with_and_after_a_batch(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(1, 10, "hall");

        var atomicIds = await session.AddShiftsReturningAtomic(1, Hall, [Shift(1), Shift(2)]);
        var atomicEmpty = await session.AddShiftsReturningAtomic(1, Hall, []);

        var withBatchIds = await session.OpenAndLogReturning(
            1,
            11,
            "annex",
            "logged",
            [Shift(3), Shift(4)]
        );

        var withBatchEmpty = await session.OpenAndLogReturning(1, 12, "empty", "logged empty", []);

        var atomicBatchIds = await session.OpenAndLogReturningAtomic(
            1,
            13,
            "wing",
            "logged atomic",
            [Shift(5), Shift(6)]
        );

        var atomicBatchEmpty = await session.OpenAndLogReturningAtomic(
            1,
            14,
            "wing empty",
            "logged atomic empty",
            []
        );

        await session.AddShiftsBetweenBlocks(1, Hall, "before empty", [], "after empty");

        await Assert.That(string.Join(",", atomicIds.Order())).IsEqualTo("1,2");
        await Assert.That(atomicEmpty).IsEmpty();
        await Assert.That(string.Join(",", withBatchIds.Order())).IsEqualTo("3,4");
        await Assert.That(withBatchEmpty).IsEmpty();
        await Assert.That(string.Join(",", atomicBatchIds.Order())).IsEqualTo("5,6");
        await Assert.That(atomicBatchEmpty).IsEmpty();
        await Assert.That(await ShiftsAsync(session)).IsEqualTo("1,2,3,4,5,6");
    }

    private static NewShift Shift(int id) => new(id, $"shift {id}", new TimeOnly(8, 0), null);

    private static async Task<string> ShiftsAsync(ISession session) =>
        string.Join(",", (await session.Shifts().ToListAsync()).Select(x => x.Id).Order());
}
