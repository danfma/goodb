using System.Globalization;
using Goodb.Providers.ConformanceTests.Schema.Stash;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What a collection of values (037) is stored as, which cannot change once packages are out: every column, byte by
/// byte, after every way of writing it, and the reading of rows stored in that form.
/// </summary>
public sealed class ValueCollectionStoredFormConformanceTests
{
    private static readonly string[] Columns =
    [
        "tags",
        "image_urls",
        "marks",
        "titles",
        "flags",
        "letters",
        "bytes",
        "shorts",
        "longs",
        "amounts",
        "ids",
        "instants",
        "clocks",
        "days",
        "times",
        "prices",
        "log",
        "answers",
        "alarms",
    ];

    // As the code of 'main' stored them, before the ports of a Map: they are never to change.
    private static readonly (string Column, string First, string Second)[] StoredOnPostgres =
    [
        (
            "tags",
            "{\"\\\"q\\\"\",\"back\\\\slash\",\"line\nbreak\ttab\",\"caf\u00e9 \ud83c\udf89\",<&'+>,\u0001,\"\",extra,more}",
            "{z}"
        ),
        (
            "image_urls",
            "{\"\\\"q\\\"\",\"back\\\\slash\",\"line\nbreak\ttab\",\"caf\u00e9 \ud83c\udf89\",<&'+>,\u0001,\"\",\"null\",<one>,two}",
            "{y}"
        ),
        ("marks", "{-2147483648,2147483647,5,6,6}", "{}"),
        (
            "titles",
            "{\"\": \"\", \"\\u0001\": \"\\u0001\", \"\\\"q\\\"\": \"\\\"q\\\"\", \"a,b\": \"changed\", \"<&'+>\": \"<&'+>\", \"new <key>\": \"new \\\"value\\\"\", \"back\\\\slash\": \"back\\\\slash\", \"caf\u00e9 \ud83c\udf89\": \"caf\u00e9 \ud83c\udf89\", \"line\\nbreak\\ttab\": \"line\\nbreak\\ttab\"}",
            "{\"k\": \"v\"}"
        ),
        ("flags", "{t,f}", "{}"),
        ("letters", "{a,\"\\\"\",\"\\\\\",\u00e9,<}", "{}"),
        ("bytes", "{0,128,255,7}", "{}"),
        ("shorts", "{-32768,32767}", "{}"),
        ("longs", "{-9223372036854775808,9223372036854775807}", "{}"),
        (
            "amounts",
            "{-0.10,0.0000000000000000000000000001,79228162514264337593543950335,3.10}",
            "{}"
        ),
        (
            "ids",
            "{0f8fad5b-d9cb-469f-a165-70867728950e,00000000-0000-0000-0000-000000000000}",
            "{}"
        ),
        ("instants", "{-infinity,infinity,\"2024-01-03 03:04:05.123456\"}", "{}"),
        (
            "clocks",
            "{\"1987-06-05 04:03:02.123456\",-infinity,infinity,\"1987-06-06 04:03:02.123456\"}",
            "{}"
        ),
        ("days", "{-infinity,infinity,2024-02-29}", "{}"),
        ("times", "{00:00:00,23:59:59.999999,12:34:56,00:00:00}", "{}"),
        (
            "prices",
            "{\"5\": \"2.00\", \"7\": \"79228162514264337593543950335\", \"8\": \"3\", \"9\": \"4\", \"-2147483648\": \"1.500\"}",
            "{}"
        ),
        (
            "log",
            "{\"2024-01-02 03:04:05.123456\": \"1987-06-05 04:03:02.123456\", \"2024-01-03 03:04:05.123456\": \"1987-06-06 04:03:02.123456\"}",
            "{}"
        ),
        ("answers", "{\"1\": \"yes\"}", "{}"),
        ("alarms", "{01:02:03,00:00:00,23:59:59.999999}", "{04:05:06.007008}"),
    ];

    // As those of PostgreSQL above.
    private static readonly (string Column, string First, string Second)[] StoredOnSqlite =
    [
        (
            "tags",
            "[\"\\u0022q\\u0022\",\"back\\\\slash\",\"line\\nbreak\\ttab\",\"caf\\u00E9 \\uD83C\\uDF89\",\"\\u003C\\u0026\\u0027\\u002B\\u003E\",\"\\u0001\",\"\",\"extra\",\"more\"]",
            "[\"z\"]"
        ),
        (
            "image_urls",
            "[\"\\u0022q\\u0022\",\"back\\\\slash\",\"line\\nbreak\\ttab\",\"caf\\u00E9 \\uD83C\\uDF89\",\"\\u003C\\u0026\\u0027\\u002B\\u003E\",\"\\u0001\",\"\",\"null\",\"\\u003Cone\\u003E\",\"two\"]",
            "[\"y\"]"
        ),
        ("marks", "[-2147483648,2147483647,5,6,6]", "[]"),
        (
            "titles",
            "{\"a,b\":\"changed\",\"\\u0022q\\u0022\":\"\\u0022q\\u0022\",\"back\\\\slash\":\"back\\\\slash\",\"line\\nbreak\\ttab\":\"line\\nbreak\\ttab\",\"caf\\u00E9 \\uD83C\\uDF89\":\"caf\\u00E9 \\uD83C\\uDF89\",\"\\u003C\\u0026\\u0027\\u002B\\u003E\":\"\\u003C\\u0026\\u0027\\u002B\\u003E\",\"\\u0001\":\"\\u0001\",\"\":\"\",\"new \\u003Ckey\\u003E\":\"new \\u0022value\\u0022\"}",
            "{\"k\":\"v\"}"
        ),
        ("flags", "[1,0]", "[]"),
        ("letters", "[\"a\",\"\\u0022\",\"\\\\\",\"\\u00E9\",\"\\u003C\"]", "[]"),
        ("bytes", "[0,128,255,7]", "[]"),
        ("shorts", "[-32768,32767]", "[]"),
        ("longs", "[-9223372036854775808,9223372036854775807]", "[]"),
        (
            "amounts",
            "[\"-0.10\",\"0.0000000000000000000000000001\",\"79228162514264337593543950335\",\"3.10\"]",
            "[]"
        ),
        (
            "ids",
            "[\"0F8FAD5B-D9CB-469F-A165-70867728950E\",\"00000000-0000-0000-0000-000000000000\"]",
            "[]"
        ),
        (
            "instants",
            "[\"0001-01-01 00:00:00.000000\",\"9999-12-31 23:59:59.999999\",\"2024-01-03 03:04:05.123456\"]",
            "[]"
        ),
        (
            "clocks",
            "[\"1987-06-05 04:03:02.123456\",\"0001-01-01 00:00:00.000000\",\"9999-12-31 23:59:59.999999\",\"1987-06-06 04:03:02.123456\"]",
            "[]"
        ),
        ("days", "[\"0001-01-01\",\"9999-12-31\",\"2024-02-29\"]", "[]"),
        ("times", "[\"00:00:00\",\"23:59:59.9999990\",\"12:34:56\",\"00:00:00\"]", "[]"),
        (
            "prices",
            "{\"-2147483648\":\"1.500\",\"7\":\"79228162514264337593543950335\",\"5\":\"2.00\",\"8\":\"3\",\"9\":\"4\"}",
            "{}"
        ),
        (
            "log",
            "{\"2024-01-02 03:04:05.123456\":\"1987-06-05 04:03:02.123456\",\"2024-01-03 03:04:05.123456\":\"1987-06-06 04:03:02.123456\"}",
            "{}"
        ),
        ("answers", "{\"1\":\"yes\"}", "{}"),
        ("alarms", "[\"01:02:03\",\"00:00:00\",\"23:59:59.9999990\"]", "[\"04:05:06.0070080\"]"),
    ];

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Every_way_of_writing_stores_the_same_bytes(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await WriteEveryWay(harness);

        var stored = await Stored(harness, provider);

        foreach (var (actual, expected) in stored.Zip(Golden(provider)))
        {
            await Assert.That(actual).IsEqualTo(expected);
        }

        await Assert.That(stored.Count).IsEqualTo(Golden(provider).Count);
    }

    // The rows are restored from the text that 'main' stored, so no writer of this code takes part in them.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Rows_stored_by_an_earlier_build_are_read_as_those_written_now(string provider)
    {
        await using var written = await ProviderHarness.CreateAsync(provider);
        await WriteEveryWay(written);
        await using var restored = await ProviderHarness.CreateAsync(provider);
        await Restore(restored, provider);

        var expected = await Read(written);
        var actual = await Read(restored);

        await Assert.That(actual.Entities).IsEqualTo(expected.Entities);
        await Assert.That(actual.Nested).IsEqualTo(expected.Nested);

        // The two are read by different ports of a Map, so neither stands for the other.
        await Assert.That(actual.Nested).IsEqualTo(actual.Shared);

        await Assert
            .That(actual.Nested)
            .Contains("Amounts=[-0.10, 0.0000000000000000000000000001,");

        await Assert
            .That(actual.Nested)
            .Contains("Log=[2024-01-02T03:04:05.1234560Z: 1987-06-05T04:03:02.1234560,");

        await Assert.That(actual.Entities).Contains("Alarms=[01:02");
    }

    private static async Task Restore(ProviderHarness harness, string provider)
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1);
        await session.AddCrate(1, 1);
        await session.AddCrate(2, 1);
        var crate = provider == "postgres" ? "stash.crate" : "\"stash.crate\"";

        foreach (
            var (column, first, second) in provider == "postgres"
                ? StoredOnPostgres
                : StoredOnSqlite
        )
        {
            foreach (var (id, content) in new[] { (1, first), (2, second) })
            {
                var literal = "'" + content.Replace("'", "''") + "'";

                // Dumped as the time of UTC, which does not depend on the zone of the connection.
                var value =
                    provider == "postgres" && column == "instants"
                        ? $"ARRAY(SELECT x AT TIME ZONE 'UTC' FROM unnest({literal}::timestamp[]) x)"
                        : literal;

                await harness.ExecuteAsync(
                    $"UPDATE {crate} SET {column} = {value} WHERE id = {id}"
                );
            }
        }
    }

    // The rows as a query of the entity gives them, and as they travel inside a collection of entities, which takes
    // fewer of the members: what both take is <c>Shared</c>, as the entity gives it.
    private static async Task<(string Entities, string Nested, string Shared)> Read(
        ProviderHarness harness
    )
    {
        await using var session = await harness.Factory.OpenSessionAsync();

        var entities = (await session.Crate(1).ToListAsync())
            .Concat(await session.Crate(2).ToListAsync())
            .Cast<object>()
            .ToList();

        var shelf = (await session.ShelfCrates(1).ToListAsync()).Single();
        var nested = shelf.Crates.OrderBy(x => x.Id).Cast<object>().ToList();
        var taken = nested[0].GetType().GetProperties().Select(x => x.Name).ToHashSet();

        return (
            string.Join('\n', entities.Select(x => Described(x, _ => true))),
            string.Join('\n', nested.Select(x => Described(x, taken.Contains))),
            string.Join('\n', entities.Select(x => Described(x, taken.Contains)))
        );
    }

    private static string Described(object crate, Func<string, bool> isTaken) =>
        string.Join(
            "; ",
            crate
                .GetType()
                .GetProperties()
                .Where(x => x.Name is not ("Shelf" or "ShelfId") && isTaken(x.Name))
                .OrderBy(x => x.Name, StringComparer.Ordinal)
                .Select(x => $"{x.Name}={Shown(x.GetValue(crate))}")
        );

    // The order of the entries of a Map and of the elements of a Set is not told.
    private static string Shown(object? value) =>
        value switch
        {
            string text => text,
            DateTime moment => moment.ToString("O", CultureInfo.InvariantCulture)
                + (moment.Kind == DateTimeKind.Local ? "local" : ""),
            System.Collections.IDictionary map => "["
                + string.Join(
                    ", ",
                    map.Keys.Cast<object>()
                        .Select(x => $"{Shown(x)}: {Shown(map[x])}")
                        .Order(StringComparer.Ordinal)
                )
                + "]",
            System.Collections.IEnumerable items => "["
                + string.Join(", ", items.Cast<object>().Select(Shown))
                + "]",
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            _ => value?.ToString() ?? "null",
        };

    private static IReadOnlyList<string> Golden(string provider) =>
        [
            .. (provider == "postgres" ? StoredOnPostgres : StoredOnSqlite).Select(x =>
                $"{x.Column}\u001f{x.First}\u001f{x.Second}"
            ),
        ];

    private static async Task WriteEveryWay(ProviderHarness harness)
    {
        await using var session = await harness.Factory.OpenSessionAsync();
        var instant = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567);
        var wall = new DateTime(1987, 6, 5, 4, 3, 2).AddTicks(1234567);
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        var texts = new[]
        {
            "a,b",
            "\"q\"",
            "back\\slash",
            "line\nbreak\ttab",
            "café 🎉",
            "<&'+>",
            "\u0001",
            "",
            "null",
        };

        await session.AddShelf(1);

        await session.AddFullCrate(
            1,
            1,
            new HashSet<string>(texts),
            texts,
            [int.MinValue, 0, int.MaxValue],
            texts.ToDictionary(x => x, x => x),
            [true, false],
            new HashSet<char> { 'a', '"', '\\', 'é' },
            [0, 128, byte.MaxValue],
            [short.MinValue, short.MaxValue],
            new HashSet<long> { long.MinValue, long.MaxValue },
            [1.500m, -0.10m, 0.0000000000000000000000000001m, decimal.MaxValue],
            new HashSet<Guid> { id, Guid.Empty },
            [
                instant,
                DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
                DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc),
            ],
            new HashSet<DateTime> { wall, DateTime.MinValue, DateTime.MaxValue },
            [DateOnly.MinValue, DateOnly.MaxValue, new DateOnly(2024, 2, 29)],
            [TimeOnly.MinValue, TimeOnly.MaxValue, new TimeOnly(12, 34, 56), new TimeOnly(5)],
            new Dictionary<int, decimal> { [int.MinValue] = 1.500m, [7] = decimal.MaxValue },
            new Dictionary<DateTime, DateTime> { [instant] = wall }
        );

        await session.TagCrate(1, "extra");
        await session.TagCrateWith(1, new HashSet<string> { "extra", "more" });
        await session.UntagCrate(1, "a,b");
        await session.UntagCrateOf(1, new HashSet<string> { "null" });
        await session.AddImage(1, "<one>");
        await session.AddImages(1, ["two", "three"]);
        await session.RemoveImage(1, "three");
        await session.RemoveImages(1, ["a,b"]);
        await session.MarkCrate(1, 5);
        await session.MarkCrateWith(1, [6, 6]);
        await session.UnmarkCrate(1, 0);
        await session.AddAmount(1, 3.10m);
        await session.RemoveAmount(1, 1.5m);
        await session.AddLetter(1, '<');
        await session.AddByte(1, 7);
        await session.AddInstant(1, instant.AddDays(1));
        await session.RemoveInstant(1, instant);
        await session.AddClock(1, wall.AddDays(1));
        await session.TitleCrate(1, "new <key>", "new \"value\"");
        await session.TitleCrate(1, "a,b", "changed");
        await session.UntitleCrate(1, "null");
        await session.PriceCrate(1, 5, 2.00m);
        await session.PriceCrateWhole(1, 8, 3m);
        await session.PriceCrateFixed(1);
        await session.LogCrate(1, instant.AddDays(1), wall.AddDays(1));
        await session.AnswerCrate(1);

        await session.AddAlarms(
            1,
            new HashSet<TimeOnly> { new(1, 2, 3), new(5), new(TimeOnly.MaxValue.Ticks) }
        );

        // A second row, whose collections are what a replacement and an insert that says nothing write.
        await session.AddCrate(2, 1);
        await session.ReplaceTags(2, new HashSet<string> { "z" });
        await session.ReplaceImages(2, ["y"]);
        await session.ReplaceTitles(2, new Dictionary<string, string> { ["k"] = "v" });

        await session.ReplaceAlarms(
            2,
            new HashSet<TimeOnly> { new(4, 5, 6, 7, 8), new(4, 5, 6, 7, 8) }
        );
    }

    // Each column of each row, as the database gives its content as text.
    private static async Task<IReadOnlyList<string>> Stored(
        ProviderHarness harness,
        string provider
    )
    {
        var stored = new List<string>();
        var crate = provider == "postgres" ? "stash.crate" : "\"stash.crate\"";

        foreach (var column in Columns)
        {
            var content =
                provider == "postgres" && column == "instants"
                    ? "ARRAY(SELECT x AT TIME ZONE 'UTC' FROM unnest(instants) x)::text"
                : provider == "postgres" ? column + "::text"
                : column;

            var rows = await harness.RowsAsync($"SELECT {content} FROM {crate} ORDER BY id");
            stored.Add($"{column}\u001f{string.Join('\u001f', rows)}");
        }

        return stored;
    }
}
