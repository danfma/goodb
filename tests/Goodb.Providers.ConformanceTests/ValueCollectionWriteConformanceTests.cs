using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Stash;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A collection of values (037) is written whole by a parameter, and changed by one statement that simultaneous ones do
/// not undo, on both databases.
/// </summary>
public sealed class ValueCollectionWriteConformanceTests
{
    private static readonly DateTime Instant = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    private static readonly string[] Texts =
    [
        "",
        "null",
        "NULL",
        "a,b",
        "{x}",
        "\"quoted\"",
        "back\\slash",
        "line\nbreak\ttab",
        "café 🎉",
        "'; DROP TABLE crate; --",
    ];

    private static readonly IReadOnlyDictionary<int, decimal> NoPrices =
        new Dictionary<int, decimal>();

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Every_type_is_read_back_as_it_was_written(string provider)
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var id = Guid.NewGuid();
        var wall = new DateTime(1987, 6, 5, 4, 3, 2).AddTicks(1234567);
        var instant = Instant.AddTicks(1234567);

        await session.AddFullCrate(
            1,
            1,
            new HashSet<string>(Texts),
            Texts,
            [int.MinValue, 0, int.MaxValue],
            Texts.ToDictionary(x => x, x => x),
            [true, false],
            new HashSet<char> { 'a', '"', '\\', 'é' },
            [0, 128, byte.MaxValue],
            [short.MinValue, short.MaxValue],
            new HashSet<long> { long.MinValue, long.MaxValue },
            [1.500m, 0.0000000000000000000000000001m, decimal.MaxValue, decimal.MinValue, -0.10m],
            new HashSet<Guid> { id, Guid.Empty },
            [instant, DateTime.SpecifyKind(DateTime.UnixEpoch, DateTimeKind.Utc)],
            new HashSet<DateTime> { wall },
            [new DateOnly(1, 1, 1), new DateOnly(9999, 12, 31)],
            [new TimeOnly(0, 0), new TimeOnly(TimeOnly.MaxValue.Ticks)],
            new Dictionary<int, decimal> { [int.MinValue] = 1.500m, [7] = decimal.MaxValue },
            new Dictionary<DateTime, DateTime> { [instant] = wall }
        );

        var crate = (await session.Crate(1).ToListAsync()).Single();

        await Assert.That(crate.Tags.SetEquals(Texts)).IsTrue();
        await Assert.That(crate.Images.SequenceEqual(Texts)).IsTrue();
        await Assert.That(crate.Marks.SequenceEqual([int.MinValue, 0, int.MaxValue])).IsTrue();
        await Assert.That(Texts.All(x => crate.Titles[x] == x)).IsTrue();
        await Assert.That(crate.Flags.SequenceEqual([true, false])).IsTrue();
        await Assert.That(crate.Letters.SetEquals(['a', '"', '\\', 'é'])).IsTrue();
        await Assert.That(crate.Bytes.SequenceEqual([(byte)0, (byte)128, byte.MaxValue])).IsTrue();
        await Assert.That(crate.Shorts.SequenceEqual([short.MinValue, short.MaxValue])).IsTrue();
        await Assert.That(crate.Longs.SetEquals([long.MinValue, long.MaxValue])).IsTrue();
        await Assert
            .That(Invariant(crate.Amounts))
            .IsEqualTo(
                "1.500 0.0000000000000000000000000001 79228162514264337593543950335 -79228162514264337593543950335 -0.10"
            );
        await Assert.That(crate.Ids.SetEquals([id, Guid.Empty])).IsTrue();
        await Assert
            .That(crate.Instants.SequenceEqual([Instant.AddTicks(1234560), DateTime.UnixEpoch]))
            .IsTrue();
        await Assert.That(crate.Clocks.Single()).IsEqualTo(wall.AddTicks(-7));
        await Assert
            .That(crate.Days.SequenceEqual([DateOnly.MinValue, DateOnly.MaxValue]))
            .IsTrue();
        await Assert
            .That(
                crate.Times.SequenceEqual([
                    TimeOnly.MinValue,
                    new TimeOnly(TimeOnly.MaxValue.Ticks - 9),
                ])
            )
            .IsTrue();
        await Assert.That(Invariant([crate.Prices[int.MinValue]])).IsEqualTo("1.500");
        await Assert.That(crate.Prices[7]).IsEqualTo(decimal.MaxValue);
        await Assert.That(crate.Log.Single().Key).IsEqualTo(Instant.AddTicks(1234560));
        await Assert.That(crate.Log.Single().Value).IsEqualTo(wall.AddTicks(-7));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_that_leaves_a_collection_out_writes_an_empty_one(string provider)
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var crate = await session.AddCrate(1, 1);

        await Assert.That(crate.Tags.Count).IsEqualTo(0);
        await Assert.That(crate.Images.Count).IsEqualTo(0);
        await Assert.That(crate.Titles.Count).IsEqualTo(0);
        await Assert.That(crate.Log.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_set_adds_only_what_it_does_not_hold(string provider)
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCrate(1, 1);

        await session.TagCrate(1, "a");
        await session.TagCrate(1, "a");
        await session.TagCrate(1, "A");
        await session.TagCrateWith(1, new HashSet<string> { "a", "b", "c" });
        await session.TagCrateWith(1, new HashSet<string>());

        await Assert.That(await Tags(session)).IsEqualTo("a A b c");

        await session.UntagCrate(1, "A");
        await session.UntagCrate(1, "absent");

        await Assert.That(await Tags(session)).IsEqualTo("a b c");

        await session.UntagCrateOf(1, new HashSet<string> { "a", "c", "absent" });

        await Assert.That(await Tags(session)).IsEqualTo("b");

        var pinned = await session.PinCrate(1);

        await Assert.That(pinned!.Tags.SetEquals(["b", "pinned"])).IsTrue();

        var replaced = await session.ReplaceTags(1, new HashSet<string> { "z" });

        await Assert.That(replaced!.SequenceEqual(["z"])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_and_a_bag_append_and_remove_every_item_that_is_equal(string provider)
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCrate(1, 1);

        await session.AddImage(1, "a");
        await session.AddImages(1, ["b", "a", "c"]);
        await session.AddImage(1, "a");
        await session.MarkCrate(1, 2);
        await session.MarkCrateWith(1, [1, 2]);

        var appended = (await session.Crate(1).ToListAsync()).Single();

        await Assert.That(string.Join(' ', appended.Images)).IsEqualTo("a b a c a");
        await Assert.That(string.Join(' ', appended.Marks)).IsEqualTo("2 1 2");

        await session.RemoveImage(1, "a");
        await session.UnmarkCrate(1, 2);

        var removed = (await session.Crate(1).ToListAsync()).Single();

        await Assert.That(string.Join(' ', removed.Images)).IsEqualTo("b c");
        await Assert.That(string.Join(' ', removed.Marks)).IsEqualTo("1");

        await session.RemoveImages(1, ["c", "b"]);

        await Assert
            .That((await session.Crate(1).ToListAsync()).Single().Images.Count)
            .IsEqualTo(0);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Values_are_equal_as_they_are_in_csharp(string provider)
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCrate(1, 1);
        var instant = Instant.AddTicks(1234567);

        await session.AddAmount(1, 1.50m);
        await session.AddAmount(1, 2m);
        await session.RemoveAmount(1, 1.5m);
        await session.AddLetter(1, 'a');
        await session.AddLetter(1, 'a');
        await session.AddByte(1, 200);
        await session.AddInstant(1, instant);
        await session.AddInstant(1, instant.AddDays(1));
        await session.RemoveInstant(1, instant.AddTicks(1));
        await session.AddClock(1, new DateTime(2000, 1, 1).AddTicks(1));
        await session.AddClock(1, new DateTime(2000, 1, 1).AddTicks(2));

        var crate = (await session.Crate(1).ToListAsync()).Single();

        await Assert.That(Invariant(crate.Amounts)).IsEqualTo("2");
        await Assert.That(crate.Letters.Count).IsEqualTo(1);
        await Assert.That(crate.Bytes.Single()).IsEqualTo((byte)200);
        await Assert.That(crate.Instants.Single()).IsEqualTo(Instant.AddDays(1).AddTicks(1234560));
        await Assert.That(crate.Clocks.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_item_of_a_map_is_set_and_removed(string provider)
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCrate(1, 1);

        foreach (var (key, value) in Texts.Zip(Texts.Reverse()))
        {
            await session.TitleCrate(1, key, value);
        }

        var titles = await session.TitleCrate(1, "", "again");

        await Assert.That(titles!.Count).IsEqualTo(Texts.Length);
        await Assert.That(titles[""]).IsEqualTo("again");
        await Assert
            .That(Texts.Skip(1).Zip(Texts.Reverse().Skip(1)).All(x => titles[x.First] == x.Second))
            .IsTrue();

        await session.UntitleCrate(1, "");
        await session.UntitleCrate(1, "absent");
        await session.PriceCrate(1, -3, 1.500m);
        await session.PriceCrate(1, -3, 2.00m);
        await session.LogCrate(1, Instant, new DateTime(2000, 1, 1));
        await session.LogCrate(1, Instant, new DateTime(2001, 1, 1));

        var crate = (await session.Crate(1).ToListAsync()).Single();

        await Assert.That(crate.Titles.Count).IsEqualTo(Texts.Length - 1);
        await Assert.That(Invariant([crate.Prices[-3]])).IsEqualTo("2.00");
        await Assert.That(crate.Log.Single().Value).IsEqualTo(new DateTime(2001, 1, 1));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_changes_the_stored_collection_on_a_conflict(string provider)
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var inserted = await session.StockCrate(1, 1, new HashSet<string> { "new" }, "again");
        var updated = await session.StockCrate(1, 1, new HashSet<string> { "other" }, "again");

        await Assert.That(inserted.SequenceEqual(["new"])).IsTrue();
        await Assert.That(updated.SequenceEqual(["new", "again"])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_change_of_a_collection_counts_the_version_of_its_owner(string provider)
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCounter(1);

        var first = await session.CountTag(1, 0, "a");
        var stale = await session.CountTag(1, 0, "b");

        var counter = (await session.Counter(1).ToListAsync()).Single();

        await Assert.That(first).IsEqualTo(1);
        await Assert.That(stale).IsEqualTo(0);
        await Assert.That(counter.Version).IsEqualTo(1);
        await Assert.That(counter.Tags.SequenceEqual(["a"])).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Changes_of_two_connections_do_not_lose_each_other(string provider)
    {
        await using var harness =
            provider == "postgres" ? await ProviderHarness.CreateAsync(provider) : null;
        await using var file = provider == "sqlite" ? await SqliteFileDatabase.CreateAsync() : null;
        var factory = harness?.Factory ?? file!.Factory;
        await using var setup = await factory.OpenSessionAsync();
        await setup.AddShelf(1);
        await setup.AddCrate(1, 1);
        const int Changes = 40;

        async Task Write(string writer)
        {
            await using var session = await factory.OpenSessionAsync();

            for (var i = 0; i < Changes; i++)
            {
                await session.TagCrate(1, $"{writer}{i}");
                await session.AddImage(1, writer);
                await session.TitleCrate(1, $"{writer}{i}", writer);
            }
        }

        await Task.WhenAll(Task.Run(() => Write("a")), Task.Run(() => Write("b")));

        var crate = (await setup.Crate(1).ToListAsync()).Single();

        await Assert.That(crate.Tags.Count).IsEqualTo(2 * Changes);
        await Assert.That(crate.Images.Count).IsEqualTo(2 * Changes);
        await Assert.That(crate.Titles.Count).IsEqualTo(2 * Changes);
    }

    // Stored as another character, it would be lost without a word; a column of one text refuses it on PostgreSQL.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_text_with_half_a_surrogate_pair_is_refused(string provider)
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCrate(1, 1);
        const string Half = "a\uD800b";

        await NotEncoded(async () => await session.AddImage(1, Half));
        await NotEncoded(async () => await session.TagCrate(1, Half));
        await NotEncoded(async () => await session.TitleCrate(1, "k", Half));
        await NotEncoded(async () => await session.TitleCrate(1, Half, "v"));
        await NotEncoded(async () => await session.ReplaceTags(1, new HashSet<string> { Half }));
    }

    // PostgreSQL has no such character in a text, and says so; SQLite keeps it in every place of a collection.
    [Test]
    public async Task Sqlite_keeps_the_character_zero_in_every_place()
    {
        await using var harness = await WithShelf("sqlite");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCrate(1, 1);
        const string Zero = "a\0b";

        await session.AddImage(1, Zero);
        await session.TagCrate(1, Zero);
        await session.TagCrate(1, Zero);
        await session.TitleCrate(1, Zero, Zero);
        await session.TitleCrate(1, Zero, Zero);

        var crate = (await session.Crate(1).ToListAsync()).Single();

        await Assert.That(crate.Images.Single() == Zero).IsTrue();
        await Assert.That(crate.Tags.Count).IsEqualTo(1);
        await Assert.That(crate.Titles.Single().Key == Zero).IsTrue();
        await Assert.That(crate.Titles.Single().Value == Zero).IsTrue();

        await session.UntitleCrate(1, "a");

        await Assert
            .That((await session.Crate(1).ToListAsync()).Single().Titles.Count)
            .IsEqualTo(1);
    }

    // The transaction of the caller goes on, so what the first statement did would be kept.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_date_of_the_wrong_kind_is_refused_before_the_first_statement(
        string provider
    )
    {
        await using var harness = await WithShelf(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddCrate(1, 1);
        var instant = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var clock = DateTime.SpecifyKind(instant, DateTimeKind.Unspecified);
        await using var transaction = await session.BeginTransactionAsync();

        await Refused(async () => await session.TagAndLog(1, "a", clock, clock));
        await Refused(async () => await session.TagAndLog(1, "b", instant, instant));
        await Refused(async () => await session.TagAndTime(1, "c", clock, clock));
        await Refused(async () => await session.TagAndTime(1, "d", instant, instant));

        var crate = (await session.Crate(1).ToListAsync()).Single();

        await Assert.That(crate.Tags.Count).IsEqualTo(0);
    }

    private static Task NotEncoded(Func<Task> write) =>
        UnencodableText.IsRefusedAsync<ArgumentException>(write);

    private static async Task Refused(Func<Task> write) =>
        await Assert.That(write).Throws<ArgumentException>();

    // The second statement starts while the row is locked, and computes its collection once the first has committed.
    [Test]
    public async Task A_change_that_waited_for_another_keeps_its_items()
    {
        await using var harness = await WithShelf("postgres");
        await using var first = await harness.Factory.OpenSessionAsync();
        await using var second = await harness.Factory.OpenSessionAsync();
        await first.AddCrate(1, 1);
        await using var transaction = await first.BeginTransactionAsync();
        await first.TagCrate(1, "first");
        await first.AddImage(1, "first");
        await first.TitleCrate(1, "first", "1");

        var waiting = Task.Run(async () =>
        {
            await second.TagCrate(1, "second");
        });

        await Task.Delay(500);
        await Assert.That(waiting.IsCompleted).IsFalse();
        await transaction.CommitAsync();
        await waiting;

        await Assert.That(await Tags(second)).IsEqualTo("first second");
    }

    private static async Task<string> Tags(ISession session) =>
        string.Join(' ', (await session.Crate(1).ToListAsync()).Single().Tags);

    private static string Invariant(IEnumerable<decimal> values) =>
        string.Join(
            ' ',
            values.Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture))
        );

    private static async Task<ProviderHarness> WithShelf(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);

        return harness;
    }
}
