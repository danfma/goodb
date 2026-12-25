using System.Globalization;
using Goodb.Providers.ConformanceTests.Schema.Typed;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A <c>TimeOnly</c> has seven decimals and both databases hold six, in values and in constraints alike.</summary>
public sealed class TimePrecisionConformanceTests
{
    [Test]
    public async Task Time_is_held_to_the_microsecond_by_both_databases()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            var last = TimeOnly.MaxValue;
            var half = new TimeOnly(10, 0, 0, 500);
            var quarter = new TimeOnly(11, 30, 0, 250);
            var noon = new TimeOnly(12, 0);

            var outcomes = new[]
            {
                "at most, last: " + await Outcome(() => session.InsertShiftAtMost(1, last)),
                "below, last: " + await Outcome(() => session.InsertShiftBelow(2, last)),
                "below, earlier: "
                    + await Outcome(() =>
                        session.InsertShiftBelow(3, last.Add(TimeSpan.FromTicks(-20)))
                    ),
                "above, the bound: " + await Outcome(() => session.InsertShiftAbove(4, half)),
                "above, later: "
                    + await Outcome(() =>
                        session.InsertShiftAbove(5, half.Add(TimeSpan.FromTicks(10)))
                    ),
                "chosen, quarter: " + await Outcome(() => session.InsertShiftChosen(6, quarter)),
                "chosen, noon: " + await Outcome(() => session.InsertShiftChosen(7, noon)),
            };

            // Seven decimals that round to the same microsecond find the row.
            var found = await session
                .ShiftsChoosing(quarter.Add(TimeSpan.FromTicks(3)))
                .ToListAsync();

            return
            [
                .. outcomes,
                string.Create(CultureInfo.InvariantCulture, $"found {found.Count}"),
            ];
        });

        var expected = new[]
        {
            "at most, last: stored",
            "below, last: refused",
            "below, earlier: stored",
            "above, the bound: refused",
            "above, later: stored",
            "chosen, quarter: stored",
            "chosen, noon: stored",
            "found 1",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    private static async Task<string> Outcome<T>(Func<ValueTask<T>> write)
    {
        try
        {
            await write();

            return "stored";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
    }
}
