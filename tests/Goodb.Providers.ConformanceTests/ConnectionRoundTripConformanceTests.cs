using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Outbox;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What a statement over the connection and the transaction of the application costs (067): the round trips of the same
/// SQL by hand, counted on the wire as the times that the client speaks after the server has answered.
/// </summary>
public sealed class ConnectionRoundTripConformanceTests
{
    private static readonly Guid North = IsolatedSchool.North;

    [Test]
    public async Task The_statements_of_a_session_cost_what_they_cost_by_hand()
    {
        await using var school = await SeededAsync();
        await using var relay = StallingRelay.To(school.ApplicationConnection);
        await using var application = await BeginAsync(school, relay);

        var byHand = await TripsAsync(
            relay,
            () => application.ExecuteAsync("SELECT id, name FROM isolation.pupil")
        );

        await using var session = application.Session(North);
        var first = await TripsAsync(relay, () => session.GetAsync(new PupilKey(1)).AsTask());
        var second = await TripsAsync(relay, () => session.GetAsync(new PupilKey(1)).AsTask());
        var write = await TripsAsync(relay, () => session.IsolatedRename(1, "new").AsTask());

        await Assert.That((byHand, first, second, write)).IsEqualTo((1, 1, 1, 1));
    }

    [Test]
    public async Task A_statement_over_several_tables_with_a_policy_takes_one_trip()
    {
        await using var school = await SeededAsync();
        await using var relay = StallingRelay.To(school.ApplicationConnection);
        await using var application = await BeginAsync(school, relay);
        await using var session = application.Session(North);

        var trips = await TripsAsync(relay, () => session.IsolatedMarks().ToListAsync());

        await Assert.That(trips).IsEqualTo(1);
    }

    [Test]
    public async Task A_stream_takes_one_trip()
    {
        await using var school = await SeededAsync();
        await using var relay = StallingRelay.To(school.ApplicationConnection);
        await using var application = await BeginAsync(school, relay);
        await using var session = application.Session(North);
        var read = new List<int>();

        var trips = await TripsAsync(
            relay,
            async () =>
            {
                await foreach (var pupil in session.IsolatedPupils())
                {
                    read.Add(pupil.Id);
                }
            }
        );

        await Assert.That(trips).IsEqualTo(1);
        await Assert.That(read).IsEquivalentTo((int[])[1]);
    }

    // The second view reads the first one, so both are asked about.
    [Test]
    public async Task A_view_takes_one_trip()
    {
        await using var school = await SeededAsync();
        await using var relay = StallingRelay.To(school.ApplicationConnection);
        await using var application = await BeginAsync(school, relay);
        await using var session = application.Session(North);

        var first = await TripsAsync(
            relay,
            () => session.NamesOfTheView().ToListAsync<PupilName>()
        );

        var second = await TripsAsync(
            relay,
            () => session.NamesOfTheView().ToListAsync<PupilName>()
        );

        await Assert.That((first, second)).IsEqualTo((1, 1));
    }

    // The statements of the block in one trip, and the release of its savepoint after their answers were read (070).
    [Test]
    public async Task The_statements_of_a_block_take_one_trip_and_its_release_another()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var role = await database.RoleAsync();
        await using var relay = StallingRelay.To(role);
        await using var application = await TenantApplication.BeginAsync(relay.Through(role));
        await application.SetAsync("outbox.tenant_id", North.ToString());
        await application.SetAsync("outbox.audit_tenant", North.ToString());

        await using var session = GoodbPostgres.CreateSession(
            application.Connection,
            application.Transaction,
            OutboxDatabase.ValuesOf(North)
        );

        var first = await TripsAsync(relay, () => session.OutboxAddOwnPair(5, 5).AsTask());
        var second = await TripsAsync(relay, () => session.OutboxAddOwnPair(6, 6).AsTask());

        await Assert.That((first, second)).IsEqualTo((2, 2));
    }

    [Test]
    public async Task A_session_without_values_takes_one_trip_for_the_role_that_needs_none()
    {
        await using var database = await OutboxDatabase.CreateAsync();
        var role = await database.RoleAsync("outbox_dispatcher");
        await using var relay = StallingRelay.To(role);
        await using var application = await TenantApplication.BeginAsync(relay.Through(role));
        await application.ExecuteAsync("SELECT 1");

        await using var session = GoodbPostgres.CreateSession(
            application.Connection,
            application.Transaction
        );

        var first = await TripsAsync(relay, () => session.OutboxMarkSent(1).AsTask());
        var second = await TripsAsync(relay, () => session.OutboxMarkSent(101).AsTask());

        await Assert.That((first, second)).IsEqualTo((1, 1));
    }

    private static async Task<IsolatedSchool> SeededAsync()
    {
        var school = await IsolatedSchool.CreateAsync();
        await school.SeedAsync();

        return school;
    }

    private static Task<TenantApplication> BeginAsync(IsolatedSchool school, StallingRelay relay) =>
        TenantApplication.BeginAsync(relay.Through(school.ApplicationConnection), North);

    private static async Task<int> TripsAsync(StallingRelay relay, Func<Task> call)
    {
        relay.CountTrips();
        await call();

        return relay.Trips;
    }
}
