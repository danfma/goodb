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

        var expected = new[]
        {
            "-32768 -2147483648 -9223372036854775808 1E+20 -1E+41 -1.25 -1",
        };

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
