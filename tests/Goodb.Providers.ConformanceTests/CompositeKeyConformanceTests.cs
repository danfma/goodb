using Goodb.Providers.ConformanceTests.Schema.Composite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>What works over entities with a composite key, and the checks of an entity that has several.</summary>
public sealed class CompositeKeyConformanceTests
{
    [Test]
    public async Task Elements_with_a_composite_key_are_read_and_joined_to_their_owner()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddShelf(1);
            await session.AddSlot(1, 1, 1, "a");
            await session.AddSlot(2, 1, 1, "b");
            await session.Reserve(1, 1, 1);

            var shelves = await session.Shelves().ToListAsync();
            var slots = await session.SlotsOfShelf(1).ToListAsync();

            return
            [
                .. shelves.Select(x =>
                    $"{x.Id}: {string.Join(",", x.Slots.Select(s => s.Label).Order())}"
                ),
                .. slots.Select(x => $"{x.Row}.{x.Column} on {x.Shelf.Id}"),
                await Outcome(async () => await session.AddSlot(1, 1, 1, "c")),
                await Outcome(async () => await session.AddSlot(3, 3, 1, "a")),
                await Outcome(async () => await session.Reserve(2, 1, 1)),
            ];
        });

        var expected = new[] { "1: a,b", "1.1 on 1", "2.1 on 1", "refused", "refused", "refused" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task Each_check_of_an_entity_is_enforced()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            return
            [
                await Outcome(async () => await session.AddMeasure(1, 9, 3)),
                await Outcome(async () => await session.AddMeasure(2, -1, 3)),
                await Outcome(async () => await session.AddMeasure(3, 1, 101)),
                await Outcome(async () => await session.AddMeasure(4, 1, 100)),
            ];
        });

        var expected = new[] { "refused", "refused", "refused", "accepted" };

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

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
