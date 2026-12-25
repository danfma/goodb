using Goodb.Providers.ConformanceTests.Schema.Stash;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A collection of values (037) is read from its one column, on both databases: in an entity, in every shape, and inside
/// a collection of entities, where collections of different lengths travel together.
/// </summary>
public sealed class ValueCollectionReadConformanceTests
{
    private static readonly DateTime Instant = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private static readonly Guid Id = new("6f9619ff-8b86-d011-b42d-00c04fc964ff");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_entity_reads_every_type_of_its_collections(string provider)
    {
        await using var harness = await Seeded(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var crate = (await session.Crate(3).ToListAsync()).Single();

        await AssertFull(
            crate.Tags,
            crate.Images,
            crate.Marks,
            crate.Titles,
            crate.Flags,
            crate.Letters,
            crate.Bytes,
            crate.Shorts,
            crate.Longs,
            crate.Amounts,
            crate.Ids,
            crate.Instants,
            crate.Clocks,
            crate.Days,
            crate.Times,
            crate.Prices,
            crate.Log
        );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Collections_of_different_lengths_are_read_inside_a_collection_of_entities(
        string provider
    )
    {
        await using var harness = await Seeded(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var crates = (await session.ShelfCrates(1).ToListAsync())
            .Single()
            .Crates.OrderBy(x => x.Id)
            .ToList();

        await Assert.That(crates.Count).IsEqualTo(3);
        await Assert.That(crates[0].Tags.Count).IsEqualTo(0);
        await Assert.That(crates[0].Titles.Count).IsEqualTo(0);
        await Assert.That(crates[0].Instants.Count).IsEqualTo(0);
        await Assert.That(crates[0].Log.Count).IsEqualTo(0);
        await Assert.That(crates[1].Tags.SequenceEqual(["one"])).IsTrue();
        await Assert.That(crates[1].Images.SequenceEqual(["a \"quoted\" \\ text"])).IsTrue();

        var full = crates[2];

        await AssertFull(
            full.Tags,
            full.Images,
            full.Marks,
            full.Titles,
            full.Flags,
            full.Letters,
            full.Bytes,
            full.Shorts,
            full.Longs,
            full.Amounts,
            full.Ids,
            full.Instants,
            full.Clocks,
            full.Days,
            full.Times,
            full.Prices,
            full.Log
        );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_set_finds_a_value_by_the_value(string provider)
    {
        await using var harness = await Seeded(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var crate = (await session.Crate(3).ToListAsync()).Single();

        await Assert.That(crate.Tags.Contains("b")).IsTrue();
        await Assert.That(crate.Tags.Contains("B")).IsFalse();
        await Assert.That(crate.Clocks.Contains(Wall(Instant))).IsTrue();
        await Assert.That(crate.Letters.SetEquals(['x', 'y', 'z'])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Shapes_compositions_let_and_into_take_the_column(string provider)
    {
        await using var harness = await Seeded(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var labels = (await session.CrateLabels(3).ToListAsync()).Single();
        var tags = (await session.CrateTags(3).ToListAsync()).Single();
        var bound = (await session.CrateLet(3).ToListAsync()).Single();
        var record = (await session.CrateInto(3).ToListAsync()).Single();

        await Assert.That(labels.Tags.Count).IsEqualTo(3);
        await Assert.That(labels.Titles["en"]).IsEqualTo("Crate");
        await Assert.That(tags.T.Count).IsEqualTo(3);
        await Assert.That(tags.P[2]).IsEqualTo(2.50m);
        await Assert.That(bound.T.Count).IsEqualTo(3);
        await Assert.That(bound.Clocks.Single().Kind).IsEqualTo(DateTimeKind.Unspecified);
        await Assert.That(record.Tags.Count).IsEqualTo(3);
        await Assert.That(record.Titles.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shape_under_a_reference_that_may_be_absent_reads_them(string provider)
    {
        await using var harness = await Seeded(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var notes = await session.NoteCrates().ToListAsync();

        await Assert.That(notes[0].Crate).IsNull();
        await Assert.That(notes[1].Crate!.Tags.Count).IsEqualTo(3);
        await Assert.That(notes[1].Crate!.Instants.Single()).IsEqualTo(Instant.AddTicks(1234560));
    }

    private static DateTime Wall(DateTime value) =>
        DateTime.SpecifyKind(value.AddTicks(1234560), DateTimeKind.Unspecified);

    private static async Task AssertFull(
        IReadOnlySet<string> tags,
        IReadOnlyList<string> images,
        IReadOnlyList<int> marks,
        IReadOnlyDictionary<string, string> titles,
        IReadOnlyList<bool> flags,
        IReadOnlySet<char> letters,
        IReadOnlyList<byte> bytes,
        IReadOnlyList<short> shorts,
        IReadOnlySet<long> longs,
        IReadOnlyList<decimal> amounts,
        IReadOnlySet<Guid> ids,
        IReadOnlyList<DateTime> instants,
        IReadOnlySet<DateTime> clocks,
        IReadOnlyList<DateOnly> days,
        IReadOnlyList<TimeOnly> times,
        IReadOnlyDictionary<int, decimal> prices,
        IReadOnlyDictionary<DateTime, DateTime> log
    )
    {
        await Assert.That(tags.SequenceEqual(["a", "b", "c"])).IsTrue();
        await Assert.That(images.SequenceEqual(["z", "y", "z"])).IsTrue();
        await Assert.That(marks.SequenceEqual([3, 1, 3])).IsTrue();
        await Assert.That(titles["en"]).IsEqualTo("Crate");
        await Assert.That(titles["pt \"br\""]).IsEqualTo("Caixa");
        await Assert.That(flags.SequenceEqual([true, false, true])).IsTrue();
        await Assert.That(letters.SetEquals(['x', 'y', 'z'])).IsTrue();
        await Assert.That(bytes.SequenceEqual([(byte)0, (byte)7, byte.MaxValue])).IsTrue();
        await Assert
            .That(shorts.SequenceEqual([short.MinValue, (short)0, short.MaxValue]))
            .IsTrue();
        await Assert.That(longs.SetEquals([long.MinValue, 0L, long.MaxValue])).IsTrue();
        await Assert
            .That(
                string.Join(
                    " ",
                    amounts.Select(x =>
                        x.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    )
                )
            )
            .IsEqualTo("1.500 -2 0.1");
        await Assert.That(ids.Contains(Id)).IsTrue();
        await Assert.That(instants.Single()).IsEqualTo(Instant.AddTicks(1234560));
        await Assert.That(instants.Single().Kind).IsEqualTo(DateTimeKind.Utc);
        await Assert.That(clocks.Single()).IsEqualTo(Wall(Instant));
        await Assert.That(clocks.Single().Kind).IsEqualTo(DateTimeKind.Unspecified);
        await Assert.That(days.Single()).IsEqualTo(new DateOnly(2024, 2, 29));
        await Assert
            .That(times.Single())
            .IsEqualTo(new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(1234560)));
        await Assert.That(prices[1]).IsEqualTo(1.25m);
        await Assert.That(prices[2]).IsEqualTo(2.50m);
        await Assert.That(log.Single().Key).IsEqualTo(Wall(Instant));
        await Assert.That(log.Single().Key.Kind).IsEqualTo(DateTimeKind.Utc);
        await Assert.That(log.Single().Value).IsEqualTo(Wall(Instant));
        await Assert.That(log.Single().Value.Kind).IsEqualTo(DateTimeKind.Unspecified);
    }

    // Written with SQL, so that what is read is the form that the columns are specified to hold: an empty crate that
    // takes every default, one with one item, and one with three.
    private static async Task<ProviderHarness> Seeded(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        var isPostgres = provider == "postgres";
        var shelf = isPostgres ? "stash.shelf" : "\"stash.shelf\"";
        var crate = isPostgres ? "stash.crate" : "\"stash.crate\"";
        var note = isPostgres ? "stash.note" : "\"stash.note\"";
        var columns =
            "id, shelf_id, tags, image_urls, marks, titles, flags, letters, bytes, shorts, longs, amounts, ids, instants, clocks, days, times, prices, log";
        var one = isPostgres
            ? "'{one}', ARRAY['a \"quoted\" \\ text']"
            : "'[\"one\"]', '[\"a \\\"quoted\\\" \\\\ text\"]'";
        var full = isPostgres ? PostgresValues : SqliteValues;

        await harness.ExecuteAsync($"INSERT INTO {shelf} (id) VALUES (1)");
        await harness.ExecuteAsync($"INSERT INTO {crate} (id, shelf_id) VALUES (1, 1)");
        await harness.ExecuteAsync(
            $"INSERT INTO {crate} (id, shelf_id, tags, image_urls) VALUES (2, 1, {one})"
        );
        await harness.ExecuteAsync($"INSERT INTO {crate} ({columns}) VALUES (3, 1, {full})");
        await harness.ExecuteAsync($"INSERT INTO {note} (id, crate_id) VALUES (1, NULL)");
        await harness.ExecuteAsync($"INSERT INTO {note} (id, crate_id) VALUES (2, 3)");

        return harness;
    }

    private const string PostgresValues = """
        '{a,b,c}', '{z,y,z}', '{3,1,3}', '{"en":"Crate","pt \"br\"":"Caixa"}', '{t,f,t}', '{x,y,z}', '{0,7,255}',
        '{-32768,0,32767}', '{-9223372036854775808,0,9223372036854775807}', '{1.500,-2,0.1}',
        '{6f9619ff-8b86-d011-b42d-00c04fc964ff}', '{"2024-01-02 03:04:05.123456+00"}',
        '{"2024-01-02 03:04:05.123456"}', '{2024-02-29}', '{23:59:59.123456}', '{"1":"1.25","2":"2.50"}',
        '{"2024-01-02 03:04:05.123456":"2024-01-02 03:04:05.123456"}'
        """;

    private const string SqliteValues = """
        '["a","b","c"]', '["z","y","z"]', '[3,1,3]', '{"en":"Crate","pt \"br\"":"Caixa"}', '[1,0,1]', '["x","y","z"]',
        '[0,7,255]', '[-32768,0,32767]', '[-9223372036854775808,0,9223372036854775807]', '["1.500","-2","0.1"]',
        '["6F9619FF-8B86-D011-B42D-00C04FC964FF"]', '["2024-01-02 03:04:05.123456"]',
        '["2024-01-02 03:04:05.123456"]', '["2024-02-29"]', '["23:59:59.1234560"]', '{"1":"1.25","2":"2.50"}',
        '{"2024-01-02 03:04:05.123456":"2024-01-02 03:04:05.123456"}'
        """;
}
