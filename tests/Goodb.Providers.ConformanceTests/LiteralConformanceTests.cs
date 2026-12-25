using System.Globalization;
using Goodb.Providers.ConformanceTests.Schema.Typed;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A literal reaches both databases as a value of the member's type.</summary>
public sealed class LiteralConformanceTests
{
    [Test]
    public async Task Literal_of_every_type_is_stored_and_read_back()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var inserted = await session.InsertLiteralSample();
            var read = (await session.SampleById(inserted.Id).ToListAsync()).Single();

            return
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{read.Id} {read.Text} {read.Letter} {read.Tiny} {read.Small} {read.Whole} {read.Big}"
                ),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{read.Single} {read.Wide} {read.Price} {read.Code}"
                ),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{read.At:O} {read.Wall:O} {read.Day:O} {read.Hour:O}"
                ),
            ];
        });

        var expected = new[]
        {
            @"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee plain \ text x 255 32767 2147483647 9223372036854775807",
            "1.5 0.25 1.25 11111111-2222-3333-4444-555555555555",
            "2024-01-01T13:00:00.0000000Z 2024-01-01T10:00:00.1234560 2024-01-02 23:59:59.9999990",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Literal_of_a_Uuid_a_Date_and_a_Time_written_by_an_update_is_read_back()
    {
        var code = Guid.Parse("abcdef01-2222-3333-4444-555555555555");

        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var inserted = await session.InsertLiteralSample();
            var updated = await session.UpdateLiteralSample(inserted.Id);
            var read = (await session.SamplesByCode(code).ToListAsync()).Single();

            return
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{updated} {read.Code} {read.Day:O} {read.Hour:O}"
                ),
            ];
        });

        var expected = new[]
        {
            "1 abcdef01-2222-3333-4444-555555555555 2024-02-29 12:00:00.0000000",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Negative_and_very_large_numbers_are_stored_and_read_back()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var inserted = await session.InsertNegativeSample();
            var read = (await session.SampleById(inserted.Id).ToListAsync()).Single();

            return
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{read.Small} {read.Whole} {read.Big} {read.Single} {read.Wide} {read.Price} {read.Raw}"
                ),
            ];
        });

        var expected = new[] { "-32768 -2147483648 -9223372036854775808 1E+20 -1E+41 -1.25 -1" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Uuid_literal_and_parameter_find_each_other()
    {
        var model = Guid.Parse("0000000a-0000-0000-0000-00000000000b");
        var literalId = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.InsertLiteralDevice();
            await session.InsertDevice(Guid.NewGuid(), model);

            var byId = await session.DeviceById(literalId).ToListAsync();
            var byModel = await session.DevicesByModel(model).ToListAsync();

            var refused = await Outcome(() =>
                session.InsertDevice(
                    Guid.NewGuid(),
                    Guid.Parse("0000000c-0000-0000-0000-00000000000d")
                )
            );

            return [$"{byId.Count} {byModel.Count} {refused}"];
        });

        await Assert.That(postgres).IsEquivalentTo(["1 2 refused"]);
        await Assert.That(sqlite).IsEquivalentTo(["1 2 refused"]);
    }

    [Test]
    public async Task Bounds_at_the_last_microsecond_agree_with_the_largest_value()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var last = DateTime.MaxValue;
            var lastUtc = DateTime.SpecifyKind(last, DateTimeKind.Utc);
            var earlier = last.AddTicks(-20);
            var earlierUtc = lastUtc.AddTicks(-20);

            return
            [
                "at most, last: " + await Outcome(() => session.InsertAtMost(1, lastUtc, last)),
                "below, last: " + await Outcome(() => session.InsertBelow(2, lastUtc, last)),
                "below, earlier: "
                    + await Outcome(() => session.InsertBelow(3, earlierUtc, earlier)),
                "checked, last: " + await Outcome(() => session.InsertChecked(4, lastUtc, last)),
                "checked, earlier: "
                    + await Outcome(() => session.InsertChecked(5, earlierUtc, earlier)),
            ];
        });

        var expected = new[]
        {
            "at most, last: stored",
            "below, last: refused",
            "below, earlier: stored",
            "checked, last: stored",
            "checked, earlier: refused",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Bounds_of_a_date_and_a_time_are_enforced()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var id = 0;

            async Task<string> Days<T>(
                Func<int, DateOnly, ValueTask<T>> add,
                params string[] values
            )
            {
                var outcomes = new List<string>();

                foreach (var value in values)
                {
                    var day = DateOnly.Parse(value, CultureInfo.InvariantCulture);
                    outcomes.Add(await Outcome(() => add(++id, day)));
                }

                return string.Join(" ", outcomes);
            }

            async Task<string> Hours<T>(
                Func<int, TimeOnly, ValueTask<T>> add,
                params string[] values
            )
            {
                var outcomes = new List<string>();

                foreach (var value in values)
                {
                    var hour = TimeOnly.Parse(value, CultureInfo.InvariantCulture);
                    outcomes.Add(await Outcome(() => add(++id, hour)));
                }

                return string.Join(" ", outcomes);
            }

            return
            [
                "starts: "
                    + await Days(
                        (key, value) => session.AddTermStart(key, value),
                        "2023-12-31",
                        "2024-01-01",
                        "2030-12-31",
                        "2031-01-01"
                    ),
                "inside: "
                    + await Days(
                        (key, value) => session.AddTermInside(key, value),
                        "2024-01-01",
                        "2024-01-02",
                        "2030-12-30",
                        "2030-12-31"
                    ),
                "opens: "
                    + await Hours(
                        (key, value) => session.AddTermOpening(key, value),
                        "07:59:59",
                        "08:00",
                        "18:00:00.5",
                        "18:00:00.6"
                    ),
                "day: "
                    + await Days(
                        (key, value) => session.AddTermDay(key, value),
                        "2024-01-03",
                        "2024-01-04"
                    ),
                "hour: "
                    + await Hours(
                        (key, value) => session.AddTermHour(key, value),
                        "10:00",
                        "11:30:00.25",
                        "10:01"
                    ),
                "noon: "
                    + await Hours(
                        (key, value) => session.AddTermNoon(key, value),
                        "12:00",
                        "12:00:01"
                    ),
            ];
        });

        var expected = new[]
        {
            "starts: refused stored stored refused",
            "inside: refused stored stored refused",
            "opens: refused stored stored refused",
            "day: stored refused",
            "hour: stored stored refused",
            "noon: stored refused",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Bounds_at_the_smallest_value_agree_with_it()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var first = DateTime.MinValue;
            var firstUtc = DateTime.SpecifyKind(first, DateTimeKind.Utc);
            var later = first.AddTicks(10);
            var laterUtc = firstUtc.AddTicks(10);

            return
            [
                "at least, first: "
                    + await Outcome(() =>
                        session.AddDawnAtLeast(
                            1,
                            firstUtc,
                            first,
                            DateOnly.MinValue,
                            DateOnly.MaxValue
                        )
                    ),
                "above, first: " + await Outcome(() => session.AddDawnAbove(2, firstUtc)),
                "above, later: " + await Outcome(() => session.AddDawnAbove(3, laterUtc)),
                "wall above, first: " + await Outcome(() => session.AddDawnWallAbove(4, first)),
                "wall above, later: " + await Outcome(() => session.AddDawnWallAbove(5, later)),
                "day above, first: "
                    + await Outcome(() => session.AddDawnDayAbove(6, DateOnly.MinValue)),
                "day above, later: "
                    + await Outcome(() => session.AddDawnDayAbove(7, DateOnly.MinValue.AddDays(1))),
                "day below, last: "
                    + await Outcome(() => session.AddDawnDayBelow(8, DateOnly.MaxValue)),
                "day below, earlier: "
                    + await Outcome(() =>
                        session.AddDawnDayBelow(9, DateOnly.MaxValue.AddDays(-1))
                    ),
            ];
        });

        var expected = new[]
        {
            "at least, first: stored",
            "above, first: refused",
            "above, later: stored",
            "wall above, first: refused",
            "wall above, later: stored",
            "day above, first: refused",
            "day above, later: stored",
            "day below, last: refused",
            "day below, earlier: stored",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    private static async Task<string> Outcome<T>(Func<ValueTask<T>> insert)
    {
        try
        {
            await insert();

            return "stored";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
    }
}
