using Goodb.Providers.ConformanceTests.Schema.Twice;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Constraints the generator would give one name are all there, and hold.</summary>
public sealed class SameNameConformanceTests
{
    [Test]
    public async Task Every_constraint_holds()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddBooking(1, 1, 1, 1);

            return
            [
                await Outcome(async () => await session.AddBooking(2, 0, 1, 2)),
                await Outcome(async () => await session.AddBooking(3, 30, 1, 3)),
                await Outcome(async () => await session.AddBooking(4, 1, 0, 4)),
                await Outcome(async () => await session.AddBooking(5, 1, 10, 5)),
                await Outcome(async () => await session.AddBooking(6, 1, 1, 1)),
                await Outcome(async () => await session.AddBooking(7, 2, 2, 7)),
            ];
        });

        var expected = new[]
        {
            "refused",
            "refused",
            "refused",
            "refused",
            "refused",
            "accepted",
        };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    private static async Task<string> Outcome(Func<Task> action)
    {
        try
        {
            await action();

            return "accepted";
        }
        catch (System.Data.Common.DbException)
        {
            return "refused";
        }
    }
}
