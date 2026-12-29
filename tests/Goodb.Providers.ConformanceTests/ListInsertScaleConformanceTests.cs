using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.Roster;

namespace Goodb.Providers.ConformanceTests;

/// <summary>An insert from a list (055): how many rows it takes, and in how many round trips.</summary>
public sealed class ListInsertScaleConformanceTests
{
    private const int Many = 20_000;

    private static readonly VenueKey Hall = new(1, 10);

    // The first items hold no value for the member that may be missing, so nothing of the array says its type.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Thousands_of_items_are_written_in_time_that_grows_with_them(string provider)
    {
        await using var harness = await WithVenueAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var shifts = Enumerable
            .Range(1, Many)
            .Select(x => new NewShift(
                x,
                $"shift {x}",
                new TimeOnly(8, 0),
                x < Many ? null : new TimeOnly(9, 0)
            ))
            .ToList();

        var watch = Stopwatch.StartNew();
        var written = await session.AddShifts(1, Hall, shifts);
        watch.Stop();

        var stored = await session.Shifts().ToListAsync();

        await Assert.That(written).IsEqualTo(Many);
        await Assert.That(stored.Count).IsEqualTo(Many);
        await Assert.That(stored.All(x => x.Name == $"shift {x.Id}")).IsTrue();
        await Assert.That(stored.All(x => x.Position == x.Id - stored[0].Id)).IsTrue();
        await Assert.That(stored.Count(x => x.EndsAt is not null)).IsEqualTo(1);

        // A join of the lists that reads every combination of the items takes minutes for these.
        await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(20));
    }

    [Test]
    [Arguments(0)]
    [Arguments(3)]
    public async Task A_parent_and_its_list_take_one_round_trip_on_PostgreSQL(int count)
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var relay = StallingRelay.To(harness.ConnectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(
            relay.Through(harness.ConnectionString)
        );

        await using var session = await factory.OpenSessionAsync();
        await session.Shifts().ToListAsync();
        relay.CountTrips();

        var written = await session.OpenVenueOf(new NewVenue(1, 10, "hall"), Shifts(count));

        await Assert.That(relay.Trips).IsEqualTo(1);
        await Assert.That(written).IsEqualTo(count);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_parent_is_kept_without_any_item_and_goes_with_one_that_is_refused(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var none = await session.OpenVenueOfTogether(new NewVenue(1, 10, "hall"), []);

        await Assert
            .That(async () =>
                await session.OpenVenueOfTogether(
                    new NewVenue(1, 11, "annex"),
                    [.. Shifts(2), .. Shifts(1)]
                )
            )
            .Throws<DbException>();

        // The key of the refused parent is free.
        var two = await session.OpenVenueOfTogether(new NewVenue(1, 11, "annex"), Shifts(2));

        await Assert.That(none).IsEqualTo(0);
        await Assert.That(two).IsEqualTo(2);
    }

    // Awaiting the mutation writes every row even when the caller ignores the returned list.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Ignoring_the_returned_list_leaves_every_row_written(string provider)
    {
        await using var harness = await WithVenueAsync(provider);

        await using (var session = await harness.Factory.OpenSessionAsync())
        {
            _ = await session.AddShiftsReturning(1, Hall, Shifts(500));
        }

        await using var other = await harness.Factory.OpenSessionAsync();

        await Assert.That((await other.Shifts().ToListAsync()).Count).IsEqualTo(500);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_amount_twice_in_another_scale_is_one_key_twice(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () =>
                await session.SaveFares([new NewFare(1.5m, "first"), new NewFare(1.50m, "last")])
            )
            .Throws<DuplicateKeyInListException>();

        await session.SaveFares([new NewFare(1.5m, "stored")]);
        await session.SaveFares([new NewFare(1.50m, "changed"), new NewFare(2m, "new")]);

        var fares = await session.Fares().ToListAsync();

        await Assert.That(string.Join(",", fares.Select(x => x.Label))).IsEqualTo("changed,new");
    }

    [Test]
    [Arguments("postgres", false)]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    [Arguments("sqlite", true)]
    public async Task Items_outside_a_partial_index_may_repeat_its_key(
        string provider,
        bool isInSql
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        ValueTask<int> Save(string note, params NewCard[] cards) =>
            isInSql ? session.SaveCardsByBadge(note, cards) : session.SaveCards(note, cards);

        await Save("first", new(1, "A", 10), new(2, "A", 20), new(3, "A", null));
        await Save("second", new(4, "A", 30), new(5, "A", null), new(6, "B", null));

        await Assert
            .That(async () => await Save("third", new(7, "C", null), new(8, "C", null)))
            .Throws<DuplicateKeyInListException>();

        await Assert
            .That(await CardsAsync(session))
            .IsEqualTo("1 first,2 first,3 second,4 second,6 second");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_changes_the_amounts_of_the_rows_that_are_there(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.RepriceOffers([
            new(1, "kept", "a", 1.25m, null),
            new(2, "kept", "b", 2m, null),
        ]);

        await session.RepriceOffers([
            new(1, "new", "a", 79228162514264.5937m, null),
            new(2, "new", "b", null, null),
            new(3, "new", "c", 0.5m, null),
        ]);

        var offers = await session.Offers().ToListAsync();

        await Assert
            .That(
                string.Join(
                    ",",
                    offers.Select(x =>
                        string.Create(CultureInfo.InvariantCulture, $"{x.Note} {x.Price}")
                    )
                )
            )
            .IsEqualTo("kept 79228162514264.5937,kept ,new 0.5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_update_reads_the_member_from_the_column_of_its_type(string provider)
    {
        const long Odd = 9_007_199_254_740_993;
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.SaveTallies([new(1, 1)]);

        await session.SaveTallies([new(1, Odd), new(2, Odd)]);

        var tallies = await session.Tallies().ToListAsync();

        await Assert.That(string.Join(",", tallies.Select(x => x.Wide))).IsEqualTo($"{Odd},{Odd}");
    }

    // Two items of one key: in the index they are refused, and outside it both are written.
    [Test]
    [Arguments("code", 5, null, true)]
    [Arguments("code", 50, null, false)]
    [Arguments("code", null, null, false)]
    [Arguments("tag", 5, null, false)]
    [Arguments("tag", 50, null, true)]
    [Arguments("slot", 5, true, true)]
    [Arguments("slot", 5, false, false)]
    [Arguments("slot", null, false, true)]
    [Arguments("shelf", 5, false, true)]
    [Arguments("shelf", 5, true, false)]
    [Arguments("shelf", 5, null, false)]
    [Arguments("rack", 5, null, true)]
    [Arguments("rack", 50, null, false)]
    public async Task A_condition_takes_the_same_items_on_both_databases(
        string key,
        int? price,
        bool? isOpen,
        bool isTwice
    )
    {
        foreach (var provider in (string[])["postgres", "sqlite"])
        {
            await using var harness = await ProviderHarness.CreateAsync(provider);
            await using var session = await harness.Factory.OpenSessionAsync();

            NewOffer Of(int id, string named) => new(id, named, $"own {id}", price, isOpen);

            await SaveAsync(session, key, [Of(1, "A")]);

            var saves = async () => await SaveAsync(session, key, [Of(2, "B"), Of(3, "B")]);

            if (isTwice)
            {
                await Assert.That(saves).Throws<DuplicateKeyInListException>().Because(provider);
            }
            else
            {
                await saves();
            }

            var ids = (await session.Offers().ToListAsync()).Select(x => x.Id);

            await Assert
                .That(string.Join(",", ids))
                .IsEqualTo(isTwice ? "1" : "1,2,3")
                .Because(provider);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_reads_the_columns_that_the_insert_leaves_out(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.SaveLiveCards("first", [new(1, "A", null)]);
        await session.SaveLiveCards("second", [new(2, "A", null), new(3, "B", null)]);

        await Assert
            .That(async () =>
                await session.SaveLiveCards("third", [new(4, "C", null), new(5, "C", null)])
            )
            .Throws<DuplicateKeyInListException>();

        await Assert.That(await CardsAsync(session)).IsEqualTo("1 second,3 second");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_member_of_the_item_stands_beside_a_missing_branch(string provider)
    {
        await using var harness = await WithVenueAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.CloseShifts(1, Hall, closes: true, [Closing(1, 9), Closing(2, null)]);
        await session.CloseShifts(1, Hall, closes: false, [Closing(3, 9)]);

        var ends = (await session.Shifts().ToListAsync()).Select(x => x.EndsAt?.Hour);

        await Assert.That(string.Join(",", ends)).IsEqualTo("9,,");
    }

    private static ValueTask<int> SaveAsync(ISession session, string key, NewOffer[] offers) =>
        key switch
        {
            "code" => session.SaveOffersByCode("saved", offers),
            "tag" => session.SaveOffersByTag("saved", offers),
            "slot" => session.SaveOffersBySlot("saved", offers),
            "shelf" => session.SaveOffersByShelf("saved", offers),
            _ => session.SaveOffersByRack("saved", offers),
        };

    private static async Task<string> CardsAsync(ISession session) =>
        string.Join(",", (await session.Cards().ToListAsync()).Select(x => $"{x.Id} {x.Note}"));

    private static NewShift Closing(int id, int? hour) =>
        new(id, "closing", new TimeOnly(8, 0), hour is { } end ? new TimeOnly(end, 0) : null);

    private static List<NewShift> Shifts(int count) =>
        [
            .. Enumerable
                .Range(1, count)
                .Select(x => new NewShift(x, $"shift {x}", new TimeOnly(8, 0), null)),
        ];

    private static async Task<ProviderHarness> WithVenueAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(1, 10, "hall");

        return harness;
    }
}
