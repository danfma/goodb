using System.Linq;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Roster;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>An insert writes one row for each item of a list, in one statement (055), on both databases.</summary>
public sealed class ListInsertConformanceTests
{
    private static readonly VenueKey Hall = new(1, 10);

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_item_of_the_list_is_a_row(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.AddShifts(
            1,
            Hall,
            [Shift(1, "early", 8), Shift(2, "late", 16)]
        );

        var shifts = await session.Shifts().ToListAsync();

        await Assert.That(written).IsEqualTo(2);
        await Assert.That(string.Join(",", shifts.Select(x => x.Name))).IsEqualTo("early,late");
        await Assert.That(shifts[0].StartsAt).IsEqualTo(new TimeOnly(8, 0));
        await Assert.That(shifts[0].EndsAt).IsEqualTo(new TimeOnly(9, 0));
        await Assert.That(shifts[0].VenueId).IsEqualTo(10);
        await Assert.That(shifts.Select(x => x.Version).Distinct().Single()).IsEqualTo(0);
        await Assert.That(shifts.All(x => x.Open)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_empty_list_writes_nothing_and_sends_nothing(string provider)
    {
        await using var harness = await WithVenue(provider);
        var log = new RecordedLog();
        await using var factory =
            provider == "postgres"
                ? GoodbPostgres.CreateSessionFactory(harness.ConnectionString, log.ForPostgreSql())
                : GoodbSqlite.CreateSessionFactory(harness.ConnectionString, log.ForSqlite());
        await using var session = await factory.OpenSessionAsync();

        var written = await session.AddShifts(1, Hall, []);
        var returned = await session.AddShiftsReturning(1, Hall, []).ToListAsync();

        await Assert.That(written).IsEqualTo(0);
        await Assert.That(returned).IsEmpty();
        await Assert.That(log.Entries.Where(x => x.Properties.ContainsKey("Sql"))).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_null_list_or_item_is_refused(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AddShift(1, Hall, null!))
            .Throws<ArgumentNullException>();
        await Assert
            .That(async () => await session.AddShifts(1, Hall, null!))
            .Throws<ArgumentNullException>();
        await Assert
            .That(async () => await session.AddShifts(1, Hall, [Shift(1, "early", 8), null!]))
            .Throws<ArgumentNullException>();
        await Assert.That(await session.Shifts().ToListAsync()).IsEmpty();
    }

    // Positions follow the list, after those the owner has.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Positions_follow_the_order_of_the_list_for_each_owner(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();

        await first.AddVenue(1, 11, "annex");
        await first.AddShifts(1, Hall, [Shift(3, "c", 8), Shift(1, "a", 9)]);
        await second.AddShifts(1, Hall, [Shift(2, "b", 10), Shift(4, "d", 11)]);
        await second.PlaceShifts(
            1,
            [
                Placed(5, "x", Hall),
                Placed(6, "y", new VenueKey(1, 11)),
                Placed(7, "z", Hall),
                Placed(8, "w", new VenueKey(1, 11)),
                Placed(9, "none", null),
            ]
        );

        var shifts = await first.Shifts().ToListAsync();
        var positions = shifts.ToDictionary(x => x.Id, x => x.Position);

        await Assert
            .That(string.Join(",", positions.OrderBy(x => x.Key).Select(x => x.Value)))
            .IsEqualTo("1,2,0,3,4,0,5,1,0");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_another_tenant_refuses_the_whole_list(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(2, 20, "other");

        await Assert
            .That(async () =>
                await session.PlaceShifts(
                    1,
                    [Placed(1, "a", Hall), Placed(2, "b", new VenueKey(2, 20))]
                )
            )
            .Throws<SharedPartMismatchException>();
        await Assert
            .That(async () => await session.PlaceShift(1, Placed(3, "c", new VenueKey(2, 20))))
            .Throws<SharedPartMismatchException>();
        await Assert
            .That(async () => await session.AddShifts(2, Hall, [Shift(4, "d", 8)]))
            .Throws<SharedPartMismatchException>();
        await Assert.That(await session.Shifts().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_record_alone_writes_its_row(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShift(1, Hall, Shift(1, "early", 8));
        await session.PlaceShift(1, Placed(2, "nowhere", null));

        var shifts = await session.Shifts().ToListAsync();

        await Assert.That(shifts[0].Name).IsEqualTo("early");
        await Assert.That(shifts[0].EndsAt).IsEqualTo(new TimeOnly(9, 0));
        await Assert.That(shifts[1].VenueId).IsNull();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_conflict_is_updated_from_the_item_of_its_row(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShifts(1, Hall, [Shift(1, "early", 8), Shift(2, "late", 16)]);

        var written = await session.SaveShifts(
            1,
            Hall,
            [Shift(2, "evening", 18), Shift(3, "night", 22)]
        );

        var shifts = await session.Shifts().ToListAsync();

        await Assert.That(written).IsEqualTo(2);
        await Assert
            .That(string.Join(",", shifts.Select(x => $"{x.Name}@{x.StartsAt.Hour}:{x.Version}")))
            .IsEqualTo("early@8:0,evening@18:1,night@22:0");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_conflict_is_ignored_item_by_item(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShifts(1, Hall, [Shift(1, "early", 8)]);

        var written = await session
            .KeepShifts(1, Hall, [Shift(1, "other", 9), Shift(2, "late", 16), Shift(2, "two", 17)])
            .ToListAsync();

        var shifts = await session.Shifts().ToListAsync();

        await Assert.That(string.Join(",", written)).IsEqualTo("2");
        await Assert.That(string.Join(",", shifts.Select(x => x.Name))).IsEqualTo("early,late");
    }

    // PostgreSQL refuses to change one row twice in a statement, and SQLite is made to.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_twice_in_the_list_is_refused_by_an_update(string provider)
    {
        await using var harness = await WithVenue(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () =>
                await session.SaveShifts(1, Hall, [Shift(1, "a", 8), Shift(1, "b", 9)])
            )
            .Throws<Exception>();
        await Assert.That(await session.Shifts().ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_is_inserted_after_its_parent(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var written = await session.OpenVenue(1, 1, "a", [Shift(1, "early", 8)]);
        var none = await session.OpenVenue(1, 2, "b", []);
        var returned = await session
            .OpenVenueReturning(1, 3, "c", [Shift(2, "x", 9), Shift(3, "y", 10)])
            .ToListAsync();

        await Assert.That(written).IsEqualTo(1);
        await Assert.That(none).IsEqualTo(0);
        await Assert.That(returned.Order().SequenceEqual([2, 3])).IsTrue();
        await Assert.That(await harness.RowsAsync(VenueCount(provider))).IsEquivalentTo(["3"]);
    }

    // The parent goes with the list that is refused.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_refused_list_takes_its_parent_with_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () =>
                await session.OpenVenue(1, 1, "a", [Shift(1, "a", 8), Shift(1, "b", 9)])
            )
            .Throws<Exception>();
        await Assert.That(await harness.RowsAsync(VenueCount(provider))).IsEquivalentTo(["0"]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_row_returned_is_read_with_what_the_database_gave_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var steps = await session.AddSteps([new("a"), new("b"), new("c")]).ToListAsync();

        await Assert
            .That(string.Join(",", steps.OrderBy(x => x.Id).Select(x => x.Label)))
            .IsEqualTo("a,b,c");
        await Assert.That(steps.Select(x => x.Id).Distinct().Count()).IsEqualTo(3);
        await Assert.That(steps.All(x => x.At > DateTime.UnixEpoch)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_of_every_type_is_written_as_a_record_alone_writes_it(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddSample(Full(1));
        await session.AddSample(Empty(2));
        await session.AddSamples([Full(3), Empty(4)]);

        // A first item that holds nothing says nothing of the type of its array.
        await session.AddSamples([Empty(6), Full(5)]);

        var samples = await session.Samples().ToListAsync();

        await Assert.That(Text(samples[2])).IsEqualTo(Text(samples[0]));
        await Assert.That(Text(samples[3])).IsEqualTo(Text(samples[1]));
        await Assert.That(Text(samples[4])).IsEqualTo(Text(samples[0]));
        await Assert.That(Text(samples[5])).IsEqualTo(Text(samples[1]));
    }

    private static string VenueCount(string provider) =>
        "SELECT CAST(count(*) AS text) FROM "
        + (provider == "postgres" ? "roster.venue" : "\"roster.venue\"");

    private static string Text(Sample x) =>
        string.Join(
            '|',
            x.Flag,
            x.Letter,
            x.Tiny,
            x.Small,
            x.Big,
            x.Single,
            x.Double,
            x.Price,
            x.Code,
            x.Seen?.ToString("O"),
            x.Wall?.ToString("O"),
            x.Day,
            x.Time?.Ticks,
            x.Bytes is null ? null : Convert.ToHexString(x.Bytes),
            x.Body,
            x.Raw,
            x.Text
        );

    private static NewSample Full(int id) =>
        new(
            id,
            true,
            'é',
            200,
            -3,
            long.MaxValue,
            1.5f,
            0.1,
            12345.6789m,
            Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"),
            new DateTime(2026, 3, 4, 5, 6, 7, 123, DateTimeKind.Utc),
            new DateTime(2026, 3, 4, 5, 6, 7, 456, DateTimeKind.Unspecified),
            new DateOnly(2026, 3, 4),
            new TimeOnly(23, 59, 58, 999),
            [0, 1, 255],
            "{\"a\":1}",
            "{ \"a\" : 1 }",
            "text \"quoted\" \\ é"
        );

    private static NewSample Empty(int id) =>
        new(
            id,
            false,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );

    private static NewShift Shift(int id, string name, int hour) =>
        new(id, name, new TimeOnly(hour, 0), new TimeOnly(hour + 1, 0));

    private static PlacedShift Placed(int id, string name, VenueKey? venue) =>
        new(id, name, new TimeOnly(8, 0), venue);

    private static async Task<ProviderHarness> WithVenue(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(1, 10, "hall");

        return harness;
    }
}
