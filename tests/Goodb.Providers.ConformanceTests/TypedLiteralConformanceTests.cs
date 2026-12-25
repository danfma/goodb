using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Moments;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A literal of a Uuid, a date or a time finds the row a parameter wrote, and a parameter finds the row a literal
/// wrote (033). On SQLite these are texts, so a literal of another form would compare wrongly without an error.
/// </summary>
public sealed class TypedLiteralConformanceTests
{
    private static readonly string[] Members = ["key", "at", "wall", "day", "hour"];

    private static readonly Guid[] Keys =
    [
        Guid.Parse("00000000-0000-0000-0000-000000000001"),
        Guid.Parse("0abcdef0-0000-0000-0000-000000000002"),
        Guid.Parse("abcdef01-2345-6789-abcd-ef0123456789"),
        Guid.Parse("fedcba98-7654-3210-fedc-ba9876543210"),
    ];

    private static readonly DateTime Midnight = new(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime[] Instants =
    [
        Midnight.AddTicks(-10),
        Midnight,
        Midnight.AddMilliseconds(500),
        Midnight.AddMilliseconds(500).AddTicks(10),
    ];

    private static readonly DateOnly[] Days =
    [
        new(2023, 12, 31),
        new(2024, 2, 29),
        new(2024, 3, 1),
        new(2024, 12, 31),
    ];

    private static readonly TimeOnly[] Hours =
    [
        new(0, 0),
        new(10, 0),
        new(10, 0, 0, 500),
        new(new TimeOnly(10, 0, 0, 500).Ticks + 10),
    ];

    [Test]
    public async Task A_literal_finds_the_rows_that_parameters_wrote()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await SeedByParameter(session);

            return
            [
                await Found(
                    "key mixed",
                    session.KeyIsMixed(),
                    session.KeyBeforeMixed(),
                    session.KeyAfterMixed()
                ),
                await Found(
                    "key upper",
                    session.KeyIsUpper(),
                    session.KeyBeforeUpper(),
                    session.KeyAfterUpper()
                ),
                await Found(
                    "key second",
                    session.KeyIsSecond(),
                    session.KeyBeforeSecond(),
                    session.KeyAfterSecond()
                ),
                await Found(
                    "at midnight",
                    session.AtIsMidnight(),
                    session.AtBeforeMidnight(),
                    session.AtAfterMidnight()
                ),
                await Found(
                    "at half",
                    session.AtIsHalf(),
                    session.AtBeforeHalf(),
                    session.AtAfterHalf()
                ),
                await Found(
                    "wall midnight",
                    session.WallIsMidnight(),
                    session.WallBeforeMidnight(),
                    session.WallAfterMidnight()
                ),
                await Found(
                    "wall half",
                    session.WallIsHalf(),
                    session.WallBeforeHalf(),
                    session.WallAfterHalf()
                ),
                await Found(
                    "day leap",
                    session.DayIsLeap(),
                    session.DayBeforeLeap(),
                    session.DayAfterLeap()
                ),
                await Found(
                    "day march",
                    session.DayIsMarch(),
                    session.DayBeforeMarch(),
                    session.DayAfterMarch()
                ),
                await Found(
                    "hour midnight",
                    session.HourIsMidnight(),
                    session.HourBeforeMidnight(),
                    session.HourAfterMidnight()
                ),
                await Found(
                    "hour ten",
                    session.HourIsTen(),
                    session.HourBeforeTen(),
                    session.HourAfterTen()
                ),
                await Found(
                    "hour half",
                    session.HourIsHalf(),
                    session.HourBeforeHalf(),
                    session.HourAfterHalf()
                ),
            ];
        });

        var expected = new[]
        {
            "key mixed: 3 | 1,2 | 4",
            "key upper: 3 | 1,2 | 4",
            "key second: 2 | 1 | 3,4",
            "at midnight: 2 | 1 | 3,4",
            "at half: 3 | 1,2 | 4",
            "wall midnight: 2 | 1 | 3,4",
            "wall half: 3 | 1,2 | 4",
            "day leap: 2 | 1 | 3,4",
            "day march: 3 | 1,2 | 4",
            "hour midnight: 1 |  | 2,3,4",
            "hour ten: 2 | 1 | 3,4",
            "hour half: 3 | 1,2 | 4",
        };

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    [Test]
    public async Task A_parameter_finds_the_rows_that_literals_wrote()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.WriteMoment1();
            await session.WriteMoment2();
            await session.WriteMoment3();
            await session.WriteMoment4();

            var found = new List<string>();

            for (var row = 0; row < 4; row++)
            {
                var instant = Instants[row];
                var wall = DateTime.SpecifyKind(instant, DateTimeKind.Unspecified);

                found.Add(
                    await Found(
                        $"key {row + 1}",
                        session.KeyIs(Keys[row]),
                        session.KeyBefore(Keys[row]),
                        session.KeyAfter(Keys[row])
                    )
                );

                found.Add(
                    await Found(
                        $"at {row + 1}",
                        session.AtIs(instant),
                        session.AtBefore(instant),
                        session.AtAfter(instant)
                    )
                );

                found.Add(
                    await Found(
                        $"wall {row + 1}",
                        session.WallIs(wall),
                        session.WallBefore(wall),
                        session.WallAfter(wall)
                    )
                );

                found.Add(
                    await Found(
                        $"day {row + 1}",
                        session.DayIs(Days[row]),
                        session.DayBefore(Days[row]),
                        session.DayAfter(Days[row])
                    )
                );

                found.Add(
                    await Found(
                        $"hour {row + 1}",
                        session.HourIs(Hours[row]),
                        session.HourBefore(Hours[row]),
                        session.HourAfter(Hours[row])
                    )
                );
            }

            return found;
        });

        var answers = new[] { "1 |  | 2,3,4", "2 | 1 | 3,4", "3 | 1,2 | 4", "4 | 1,2,3 | " };

        var expected = string.Join(
            '\n',
            from row in Enumerable.Range(1, 4)
            from member in Members
            select $"{member} {row}: {answers[row - 1]}"
        );

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(expected);
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(expected);
    }

    [Test]
    public async Task A_literal_is_compared_wherever_a_comparison_is_written()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await SeedByParameter(session);
            await session.AddSeen(2, new DateOnly(2024, 5, 5));
            await session.AddNote(7, 1);
            await session.AddNote(8, 2);

            var owner = Guid.Parse("abcdef01-0000-0000-0000-00000000000a");
            await session.AddOwner(owner);
            await session.AddPet(1, owner);
            await session.WritePet();

            return
            [
                "key in: " + await Ids(session.KeyIn()),
                "ticket not in: " + await Ids(session.TicketNotIn()),
                "ticket is: " + await Ids(session.TicketIs()),
                "at in: " + await Ids(session.AtIn()),
                "wall not in: " + await Ids(session.WallNotIn()),
                "day in: " + await Ids(session.DayIn()),
                "hour in: " + await Ids(session.HourIn()),
                "hour is not: " + await Ids(session.HourIsNot()),
                "on the left: " + await Ids(session.DayOnTheLeft()),
                "chosen: " + await Ids(session.AtChosen()),
                "seen: " + await Ids(session.SeenIs()),
                "seen or day: " + await Ids(session.SeenOrDay()),
                "seen between: " + await Ids(session.SeenBetween()),
                "notes: "
                    + string.Join(
                        ',',
                        (await session.NotesOfDay().ToListAsync()).Select(x => x.Id)
                    ),
                "pets: "
                    + string.Join(
                        ',',
                        (await session.PetsOf(owner).ToListAsync()).Select(x => x.Id)
                    ),
                "pets by literal: "
                    + string.Join(
                        ',',
                        (await session.PetsOfLiteral().ToListAsync()).Select(x => x.Id)
                    ),
            ];
        });

        var expected = new[]
        {
            "key in: 2,3",
            "ticket not in: 1,4",
            "ticket is: 3",
            "at in: 2,3",
            "wall not in: 1,4",
            "day in: 2,4",
            "hour in: 1,3",
            "hour is not: 1,2,4",
            "on the left: 1,2",
            "chosen: 2,3",
            "seen: 2",
            "seen or day: 1,3,4",
            "seen between: 2",
            "notes: 8",
            "pets: 1,2",
            "pets by literal: 1,2",
        };

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    [Test]
    public async Task An_update_and_a_delete_filter_and_write_by_literals()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await SeedByParameter(session);

            var updated = await session.RewriteMoment();
            var instant = new DateTime(2029, 12, 31, 23, 0, 0, DateTimeKind.Utc).AddTicks(10);
            var at = await Ids(session.AtIs(instant));
            var day = await Ids(session.DayIs(new DateOnly(2030, 1, 1)));
            var hour = await Ids(session.HourIs(new TimeOnly(10L)));
            var deleted = await session.DeleteBeforeMarch();
            var left = await Ids(session.AtAfter(DateTime.UnixEpoch));

            return
            [
                $"updated {updated}: at {at}, day {day}, hour {hour}",
                $"deleted {deleted}: left {left}",
            ];
        });

        var expected = new[] { "updated 1: at 3, day 3, hour 3", "deleted 1: left 2,3,4" };

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    [Test]
    public async Task A_literal_of_the_first_and_the_last_value_is_that_of_the_parameter()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddEra(
                1,
                DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
                DateTime.MinValue,
                DateOnly.MinValue
            );

            await session.AddEra(
                2,
                DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc),
                DateTime.MaxValue,
                DateOnly.MaxValue
            );

            await session.WriteLastEra();

            var first = await session.ErasAtFirst().ToListAsync();
            var last = await session.ErasAtLast().ToListAsync();

            return
            [
                "first: " + string.Join(',', first.Select(x => x.Id)),
                "last: " + string.Join(',', last.Select(x => x.Id)),
            ];
        });

        var expected = new[] { "first: 1", "last: 2,3" };

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', expected));
    }

    private static async Task SeedByParameter(ISession session)
    {
        for (var row = 0; row < 4; row++)
        {
            await session.AddMoment(
                row + 1,
                Keys[row],
                Instants[row],
                DateTime.SpecifyKind(Instants[row], DateTimeKind.Unspecified),
                Days[row],
                Hours[row]
            );
        }
    }

    private static async Task<string> Found(
        string name,
        IAsyncEnumerable<Moment> equal,
        IAsyncEnumerable<Moment> before,
        IAsyncEnumerable<Moment> after
    ) => $"{name}: {await Ids(equal)} | {await Ids(before)} | {await Ids(after)}";

    private static async Task<string> Ids(IAsyncEnumerable<Moment> rows) =>
        string.Join(',', (await rows.ToListAsync()).Select(x => x.Id));
}
