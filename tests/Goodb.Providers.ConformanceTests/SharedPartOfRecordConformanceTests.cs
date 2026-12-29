using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Roster;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A key of another owner that comes from a member of a record (055) is found in C#, before anything is sent, so that a
/// transaction stays able to commit (040).
/// </summary>
public sealed class SharedPartOfRecordConformanceTests
{
    private static readonly VenueKey Hall = new(1, 10);

    private static readonly VenueKey Other = new(2, 20);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_refused_key_leaves_the_transaction_able_to_commit(string provider)
    {
        await using var harness = await WithVenuesAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var refused = new Func<Task>[]
        {
            async () => await session.PlaceShifts(1, [Placed(1, Hall), Placed(2, Other)]),
            async () => await session.PlaceShift(1, Placed(3, Other)),
            async () => await session.PlaceTenantShifts([Of(1, 4, Hall), Of(1, 5, Other)]),
            async () => await session.PlaceTenantShift(Of(2, 6, Hall)),
            async () => await session.GatherShifts(Hall, [Of(1, 7, null), Of(2, 8, null)]),
            async () => await session.OpenAndPlace(1, 11, "annex", [Placed(9, Other)]),
            async () => await session.MoveTenantShift(Of(1, 50, Other)),
        };

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.PlaceShift(1, Placed(50, Hall));

            foreach (var write in refused)
            {
                await Assert.That(write).Throws<SharedPartMismatchException>();
            }

            // Nothing of OpenAndPlace ran, so the venue it would have opened is not there.
            await session.AddVenue(1, 11, "annex");

            await session.PlaceTenantShifts([Of(1, 51, Hall), Of(2, 52, Other), Of(2, 53, null)]);
            await transaction.CommitAsync();
        }

        var shifts = await session.Shifts().ToListAsync();

        await Assert
            .That(string.Join(",", shifts.Select(x => $"{x.Id}:{x.TenantId}.{x.Venue?.Id}")))
            .IsEqualTo("50:1.10,51:1.10,52:2.20,53:2.");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_good_key_of_a_record_is_written_and_moved(string provider)
    {
        await using var harness = await WithVenuesAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.PlaceTenantShift(Of(1, 1, null));
        await session.OpenAndPlace(1, 11, "annex", [Placed(2, new VenueKey(1, 11))]);

        await Assert.That(await session.MoveTenantShift(Of(1, 1, Hall))).IsEqualTo(1);

        var shifts = await session.Shifts().ToListAsync();

        await Assert.That(string.Join(",", shifts.Select(x => x.Venue?.Id))).IsEqualTo("10,11");
    }

    // What C# finds after a statement ran forbids committing the caller's transaction (070).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_refused_key_found_after_a_statement_forbids_commit(string provider)
    {
        await using var harness = await WithVenuesAsync(provider);

        var refused = new Func<ISession, Task>[]
        {
            async s => await s.OpenAndAttachShift(1, 11, "annex", Of(2, 1, null)),
            async s => await s.OpenAndAttachShifts(1, 12, "wing", [Of(1, 2, null), Of(2, 3, null)]),
        };

        foreach (var write in refused)
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await using var transaction = await session.BeginTransactionAsync();

            await Assert
                .That(async () => await write(session))
                .Throws<SharedPartMismatchException>();

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await using var verify = await harness.Factory.OpenSessionAsync();

        await Assert.That(await verify.Shifts().ToListAsync()).IsEmpty();
    }

    [Test]
    public async Task A_key_of_another_tenant_than_the_session_leaves_the_transaction_able_to_commit()
    {
        await using var school = await IsolatedSchool.CreateAsync();
        await using var session = await school.OpenAsync(IsolatedSchool.North);

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.TenantKeyAddOperation(1, "own");

            await Assert
                .That(async () =>
                    await session.TenantKeyAddSteps([
                        new Schema.Isolation.NewStep(
                            10,
                            new OperationKey(IsolatedSchool.North, 1),
                            "kept"
                        ),
                        new Schema.Isolation.NewStep(
                            11,
                            new OperationKey(IsolatedSchool.South, 1),
                            "planted"
                        ),
                    ])
                )
                .Throws<SharedPartMismatchException>();

            await transaction.CommitAsync();
        }

        var names = await school.RowsAsOwnerAsync("SELECT name FROM isolation.operation");
        var steps = await school.RowsAsOwnerAsync("SELECT title FROM isolation.step");

        await Assert.That(names.Count).IsEqualTo(1);
        await Assert.That(steps).IsEmpty();
    }

    [Test]
    [Arguments("postgres", 0)]
    [Arguments("postgres", 1)]
    [Arguments("postgres", 2)]
    [Arguments("sqlite", 0)]
    [Arguments("sqlite", 1)]
    [Arguments("sqlite", 2)]
    public async Task A_refused_item_of_a_list_says_its_position_and_parameter_and_no_value(
        string provider,
        int badIndex
    )
    {
        await using var harness = await WithVenuesAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var wrongVenue = new VenueKey(987654, 456789);

        var placed = Enumerable
            .Range(0, 3)
            .Select(i => new PlacedShift(
                100 + i,
                i == badIndex ? "secret-shift-name" : $"good-{i}",
                new TimeOnly(8, 0),
                i == badIndex ? wrongVenue : Hall
            ))
            .ToArray();

        var withTenants = Enumerable
            .Range(0, 3)
            .Select(i => new TenantShift(
                1,
                200 + i,
                i == badIndex ? "secret-shift-name" : $"good-{i}",
                new TimeOnly(8, 0),
                i == badIndex ? wrongVenue : Hall
            ))
            .ToArray();

        var gathered = Enumerable
            .Range(0, 3)
            .Select(i => new TenantShift(
                i == badIndex ? 987654 : 1,
                300 + i,
                i == badIndex ? "secret-shift-name" : $"good-{i}",
                new TimeOnly(8, 0),
                null
            ))
            .ToArray();

        var expectedMessage =
            $"The key given to 'venue' of 'roster.Shift' for item at index {badIndex} "
            + "does not share 'tenant_id' with the row. Nothing was written. (Parameter 'shifts')";

        var checks = new Func<Task>[]
        {
            async () => await session.PlaceShifts(1, placed),
            async () => await session.PlaceTenantShifts(withTenants),
            async () => await session.GatherShifts(Hall, gathered),
            async () => await session.OpenAndAttachShifts(1, 30 + badIndex, "annex", gathered),
        };

        foreach (var write in checks)
        {
            var failure = await Assert.That(write).Throws<SharedPartMismatchException>();

            await Assert.That(failure!.Entity).IsEqualTo("roster.Shift");
            await Assert.That(failure.Reference).IsEqualTo("venue");
            await Assert.That(failure.Member).IsEqualTo("tenant_id");
            await Assert.That(failure.Position).IsEqualTo(badIndex);
            await Assert.That(failure.Message).IsEqualTo(expectedMessage);
            await Assert.That(failure.Message).DoesNotContain("987654");
            await Assert.That(failure.Message).DoesNotContain("456789");
            await Assert.That(failure.Message).DoesNotContain("secret-shift-name");
        }

        await Assert.That(await session.Shifts().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_refused_key_outside_of_a_list_item_has_no_position_and_keeps_the_plain_message(
        string provider
    )
    {
        await using var harness = await WithVenuesAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.PlaceShift(1, Placed(50, Hall));

        const string ExpectedMessage =
            "The key given to 'venue' of 'roster.Shift' does not share 'tenant_id' with the row. "
            + "Nothing was written.";

        var writes = new Func<Task>[]
        {
            async () => await session.PlaceShift(1, Placed(1, Other)),
            async () => await session.PlaceTenantShift(Of(2, 2, Hall)),
            async () => await session.MoveTenantShift(Of(1, 50, Other)),
            async () =>
                await session.AddShifts(
                    2,
                    Hall,
                    [new NewShift(3, "early", new TimeOnly(8, 0), new TimeOnly(9, 0))]
                ),
        };

        foreach (var write in writes)
        {
            var failure = await Assert.That(write).Throws<SharedPartMismatchException>();

            await Assert.That(failure!.Position).IsNull();
            await Assert.That(failure!.Message).IsEqualTo(ExpectedMessage);
        }
    }

    [Test]
    public async Task Nothing_is_allocated_for_each_item_that_is_compared()
    {
        await using var harness = await WithVenuesAsync("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();

        // What is compiled or cached on the first call is not of the items.
        AllocatedByRefusing(session, 10);

        var few = AllocatedByRefusing(session, 10);
        var many = AllocatedByRefusing(session, 10_000);

        await Assert.That(many - few).IsLessThan(1_000);
    }

    // The last item is the one refused, so that every item is compared, and the call ends before it waits for anything.
    private static long AllocatedByRefusing(ISession session, int items)
    {
        var shifts = Enumerable.Range(1, items).Select(x => Placed(x, Hall)).ToList();
        shifts[^1] = Placed(items, Other);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var refused = session.PlaceShifts(1, shifts);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        return refused.IsFaulted
            ? allocated
            : throw new InvalidOperationException("The list was not refused before it was sent.");
    }

    private static PlacedShift Placed(int id, VenueKey? venue) =>
        new(id, "shift", new TimeOnly(8, 0), venue);

    private static TenantShift Of(int tenant, int id, VenueKey? venue) =>
        new(tenant, id, "shift", new TimeOnly(8, 0), venue);

    private static async Task<ProviderHarness> WithVenuesAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(1, 10, "hall");
        await session.AddVenue(2, 20, "other");

        return harness;
    }
}
