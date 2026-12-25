using Goodb.Providers.ConformanceTests.Schema.Bounds;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>The bounds of a date and of a time of day hold on both databases.</summary>
public sealed class BoundConformanceTests
{
    [Test]
    public async Task A_value_outside_its_bounds_is_refused()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            return
            [
                await Outcome(async () => await session.AddShift(1, Day(2019), Hour(9))),
                await Outcome(async () => await session.AddShift(2, Day(2030), Hour(9))),
                await Outcome(async () => await session.AddShift(3, Day(2025), Hour(7))),
                await Outcome(async () => await session.AddShift(4, Day(2025), Hour(19))),
                await Outcome(async () => await session.AddShift(5, Day(2020), Hour(8))),
                await Outcome(async () => await session.AddShift(6, Day(2029), Hour(18))),
            ];
        });

        var expected = new[]
        {
            "refused",
            "refused",
            "refused",
            "refused",
            "accepted",
            "accepted",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_bound_with_a_fraction_of_a_second_holds_to_the_microsecond()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var bound = new TimeOnly(18, 0, 0, 500);

            return
            [
                await Outcome(async () => await session.AddBreak(1, bound)),
                await Outcome(async () => await session.AddBreak(2, Hour(18))),
                await Outcome(async () =>
                    await session.AddBreak(3, bound.Add(TimeSpan.FromMicroseconds(1)))
                ),
            ];
        });

        var expected = new[] { "accepted", "accepted", "refused" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    private static DateOnly Day(int year) => new(year, 1, 1);

    private static TimeOnly Hour(int hour) => new(hour, 0);

    private static async Task<string> Outcome(Func<Task> write)
    {
        try
        {
            await write();

            return "accepted";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
    }
}
