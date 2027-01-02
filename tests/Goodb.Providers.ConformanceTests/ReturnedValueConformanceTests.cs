using Goodb.Abstractions.Sessions;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Isolation;
using Goodb.Providers.ConformanceTests.Schema.Readings;
using Goodb.UserTypes.Domain;
using TUnit.Assertions.Enums;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// <c>returning</c> gives the values that a <c>select</c> of the same gives of the written row, and a <c>select</c> gives a
/// value alone as <c>returning</c> does (127).
/// </summary>
public sealed class ReturnedValueConformanceTests
{
    private static readonly Guid Token = new("018f4e5a-0000-7000-8000-0000000000ab");

    private static readonly DateTime Taken = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);

    private static readonly DateTime Local = new(2026, 3, 4, 2, 6, 7, DateTimeKind.Unspecified);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_gives_each_kind_as_a_query_reads_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness.Factory);

        var written = (await session.TouchReading(1, 100, 12))!;
        var read = (await session.KindsOfReading(1, 100))!;

        await Assert.That(Written(written)).IsEqualTo(Written(read));

        await Assert.That(written.Id).IsEqualTo(7);
        await Assert.That(written.ReadingId).IsEqualTo(1);
        await Assert.That(written.Cost).IsEqualTo(30m);
        await Assert.That(written.Lowered).IsEqualTo(2.25m);
        await Assert.That(written.Off).IsEqualTo(0.25m);
        await Assert.That(written.Scaled).IsEqualTo(3.0);
        await Assert.That((written.IsDone, written.IsBig)).IsEqualTo((false, true));
        await Assert.That(written.State).IsEqualTo(TicketState.Closed);
        await Assert.That(written.On).IsEqualTo(new DateOnly(2026, 3, 4));
        await Assert.That(written.At).IsEqualTo(new TimeOnly(8, 30, 15));
        await Assert.That(written.Taken).IsEqualTo(Taken);
        await Assert.That(written.Taken.Kind).IsEqualTo(read.Taken.Kind);
        await Assert.That(written.Local).IsEqualTo(Local);
        await Assert.That(written.Last).IsEqualTo(Taken);
        await Assert.That(written.Year).IsEqualTo(2026);
        await Assert.That(written.Folded).IsEqualTo("one");
        await Assert.That(written.Key).IsEqualTo(Token);
        await Assert.That(written.ByCaller).IsEqualTo(112);
        await Assert.That(written.Steady).IsEqualTo(30m);
        await Assert.That(written.None).IsEqualTo("none");
        await Assert.That(written.CheckedBy).IsNull();
        await Assert.That((written.Net, written.Doubled)).IsEqualTo((2.25m, 24));
        await Assert.That((written.KeptNet, written.KeptSize)).IsEqualTo((2.25m, "big"));
        await Assert.That(written.KeptLocal).IsEqualTo(Local);
        await Assert.That(await session.TouchReading(99, 100, 12)).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_delete_gives_them_of_the_row_that_it_dropped(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness.Factory);

        var read = (await session.KindsOfReading(2, 5))!;
        var dropped = (await session.DropReading(2, 5))!;

        await Assert.That(Written(dropped)).IsEqualTo(Written(read));
        await Assert.That(dropped.ByCaller).IsEqualTo(25);
        await Assert.That(await session.KindsOfReading(2, 5)).IsNull();
        await Assert.That(await session.DropReading(2, 5)).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_from_a_list_gives_them_in_its_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddStation(7, "north");

        var added = await session.AddReadings([
            Reading(5, "FIVE", 20, 1.5m),
            Reading(3, "Three", 2, 0.1m),
        ]);

        await Assert
            .That(added)
            .IsEquivalentTo(
                [
                    new AddReadingsResult(5, 40, 30m, 1.5m, "big", "five"),
                    new AddReadingsResult(3, 4, 0.2m, 0.1m, "small", "three"),
                ],
                CollectionOrdering.Matching
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_alone_is_what_the_row_has_after_the_write(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness.Factory);

        await Assert.That(await session.FoldCodes(20)).IsEquivalentTo(["two"]);
        await Assert.That(await session.FoldCodes(21)).IsEmpty();
        await Assert.That(await session.CostOfOne(1)).IsEqualTo(7.5m);
        await Assert.That(await session.CostOfOne(99)).IsNull();
        await Assert.That(await session.NetOfOne(1)).IsEqualTo(1.5m);
        await Assert.That(await session.KeptOfOne(1)).IsEqualTo(0.5m);
        await Assert.That((await session.KeptListOfOne(1))!.KeptNet).IsEqualTo(1.5m);
        await Assert.That((await session.NetListOfOne(1))!.Net).IsEqualTo(0.5m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_update_of_chosen_rows_gives_them(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness.Factory);

        await Assert
            .That(await session.TakeReadings(1, 10))
            .IsEquivalentTo([new TakeReadingsResult(1, 13, 7.5m)]);

        if (provider == "postgres")
        {
            await Assert
                .That(await session.TakeFreeReadings(1, 10))
                .IsEquivalentTo([new TakeFreeReadingsResult(1, 14, 10m)]);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_gives_them_of_the_row_that_is_stored(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness.Factory);

        await Assert
            .That(await session.SaveReading(Reading(1, "x", 4, 9m), 10))
            .IsEqualTo(new SaveReadingResult(1, 14, 10m, 2.5m));

        await Assert
            .That(await session.SaveReading(Reading(8, "x", 4, 9m), 10))
            .IsEqualTo(new SaveReadingResult(8, 14, 36m, 9m));

        await Assert
            .That(await session.KeepReading(Reading(2, "x", 4, 9m), 10))
            .IsEqualTo(new KeepReadingResult(2, 30, 70m, 3.5m, new DateOnly(2026, 3, 4)));

        await Assert
            .That(await session.KeepReading(Reading(9, "x", 4, 9m), 10))
            .IsEqualTo(new KeepReadingResult(9, 14, 36m, 9m, new DateOnly(2026, 3, 4)));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_from_a_list_gives_them_of_every_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness.Factory);

        var day = new DateOnly(2026, 3, 4);

        await Assert
            .That(
                await session.KeepReadings(
                    [Reading(2, "x", 4, 9m), Reading(8, "x", 4, 9m), Reading(1, "x", 4, 9m)],
                    10
                )
            )
            .IsEquivalentTo([
                new KeepReadingsResult(1, 12, 5m, 2.5m, day),
                new KeepReadingsResult(2, 30, 70m, 3.5m, day),
                new KeepReadingsResult(8, 14, 36m, 9m, day),
            ]);

        await Assert
            .That(await session.SaveReadings([Reading(2, "x", 5, 9m), Reading(9, "x", 4, 9m)], 10))
            .IsEquivalentTo(
                [new SaveReadingsResult(2, 15, 17.5m), new SaveReadingsResult(9, 14, 36m)],
                CollectionOrdering.Matching
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_holds_a_computed_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness.Factory);

        // 2.5 * 3 + 1, which the other row then has as its price.
        await Assert
            .That(await session.CarryReading(1, 2, 1))
            .IsEqualTo(new CarryReadingResult(2, 9.5m, 8.5m));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_call_of_a_function_is_made_once_where_it_stands(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        // SQLite has no function that makes a Uuid, so the application gives it one, which counts its calls.
        var calls = 0;

        await using var registering =
            provider == "sqlite"
                ? GoodbSqlite.CreateSessionFactory(
                    harness.ConnectionString,
                    new SqliteOptions
                    {
                        ConfigureConnection = connection =>
                            connection.CreateFunction(
                                "calls_new_id",
                                () =>
                                {
                                    calls++;

                                    return Guid.NewGuid().ToString("D").ToUpperInvariant();
                                }
                            ),
                    }
                )
                : null;

        await using var session = await SeededAsync(registering ?? harness.Factory);
        var before = DateTime.UtcNow.AddMinutes(-5);
        var stamped = (await session.StampReading(1))!;

        await Assert.That(stamped.At).IsBetween(before, before.AddMinutes(10));
        await Assert.That(stamped.Made).IsNotEqualTo(Guid.Empty);
        await Assert.That(stamped.Again).IsNotEqualTo(stamped.Made);

        if (provider == "sqlite")
        {
            await Assert.That(calls).IsEqualTo(2);
        }
    }

    [Test]
    public async Task Under_a_policy_it_gives_those_of_the_tenant_alone()
    {
        await using var school = await IsolatedSchool.CreateAsync();

        foreach (var (tenant, id) in new[] { (IsolatedSchool.North, 1), (IsolatedSchool.South, 2) })
        {
            await using var session = await school.OpenAsync(tenant);

            await session.ReachAddCrate(
                tenant,
                3,
                4,
                "crate",
                1,
                new HashSet<string>(),
                new Dictionary<string, decimal>()
            );

            await session.ReachAddParcel(id, 3, new CrateKey(tenant, 3, 4), "new");
        }

        await using var north = await school.OpenAsync(IsolatedSchool.North);

        await Assert
            .That(await north.ReachWeighParcels("seen"))
            .IsEquivalentTo([new ReachWeighParcelsResult(1, true, 13)]);

        await Assert
            .That(await school.RowsAsOwnerAsync("SELECT note FROM isolation.parcel ORDER BY id"))
            .IsEquivalentTo(["seen", "new"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_gives_a_value_alone(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await SeededAsync(harness.Factory);

        await session.TouchReading(1, 0, 3);

        await Ordered(session.Codes(), ["ONE", "Two"]);
        await Ordered(session.Notes(), [(string?)null, null]);
        await Ordered(session.StationNames(), ["north", "north"]);
        await Ordered(session.StationsMet(), ["north"]);
        await Ordered(session.FoldedCodes(), ["one", "two"]);
        await Ordered(session.LetCodes(), ["one", "two"]);
        await Ordered(session.Costs(), [7.5m, 70m]);
        await Ordered(session.KeptNets(), [2.25m, 3.5m]);
        await Ordered(session.Closings(), [(DateTime?)null, null]);
        await Ordered(session.Discounts(), [(decimal?)0.25m, null]);
        await Ordered(session.RaisedDiscounts(), [(decimal?)0.5m, null]);
        await Ordered(session.Checkers(), [(StationKey?)null, null]);
        await Ordered(session.Phases(), [TicketState.Closed, TicketState.Closed]);
        await Ordered(session.Days(), [new DateOnly(2026, 3, 4), new DateOnly(2026, 3, 4)]);
        await Ordered(session.CountedStations(), [2]);

        await Assert.That(await session.CodeOf(1)).IsEqualTo("ONE");
        await Assert.That(await session.CodeOf(99)).IsNull();
        await Assert.That(await session.StationNameOf(1)).IsEqualTo("north");
        await Assert.That(await session.StationNameOf(99)).IsNull();
        await Assert.That(await session.CostOf(2)).IsEqualTo(70m);
        await Assert.That(await session.CostOf(99)).IsNull();

        await Assert
            .That(await session.StreamedCodes().ToListAsync())
            .IsEquivalentTo(["ONE", "Two"]);

        await Assert
            .That(await session.StreamedNotes().ToListAsync())
            .IsEquivalentTo([(string?)null, null]);
    }

    private static async Task Ordered<T>(ValueTask<IReadOnlyList<T>> asked, T[] expected) =>
        await Assert.That(await asked).IsEquivalentTo(expected, CollectionOrdering.Matching);

    // The records differ in name alone, so what they write of themselves tells them apart by every member.
    private static string Written(object row)
    {
        var text = row.ToString()!;

        return text[text.IndexOf('{')..];
    }

    private static NewReading Reading(int id, string code, int amount, decimal price) =>
        new(
            id,
            new StationKey(7),
            code,
            amount,
            price,
            TicketState.Closed,
            new DateOnly(2026, 3, 4),
            new TimeOnly(8, 30, 15),
            Taken,
            Local,
            Token
        );

    private static async Task<ISession> SeededAsync(ISessionFactory factory)
    {
        var session = await factory.OpenSessionAsync();
        await session.AddStation(7, "north");
        await session.AddReadings([Reading(1, "ONE", 2, 2.5m), Reading(2, "Two", 20, 3.5m)]);

        return session;
    }
}
