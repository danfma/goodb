using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Held;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// What a parameter of the type it meets does in each place that takes one, on both databases; the build refuses the
/// other types (HeldParameterTypeTests).
/// </summary>
public sealed class HeldParameterConformanceTests
{
    [Test]
    public async Task A_parameter_orders_the_rows()
    {
        await AssertBoth(
            async session =>
                [
                    Ids(await session.ItemsWithFirst(20L).ToListAsync()),
                    Ids(await session.ItemsByDistance(10.5m).ToListAsync()),
                ],
            "2,1,3",
            "3,2,1"
        );
    }

    [Test]
    public async Task A_parameter_bounds_the_page()
    {
        await AssertBoth(
            async session => [Ids(await session.ItemPage((byte)1, (short)1).ToListAsync())],
            "2"
        );
    }

    [Test]
    public async Task A_parameter_is_computed_and_stored()
    {
        await AssertBoth(
            async session =>
                [
                    Ids(await session.ItemsOver((short)5, 24L).ToListAsync()),
                    $"raised {await session.RaisePrice(1, (short)2)}",
                    .. Rows(await session.HeldItems().ToListAsync()),
                ],
            "2,3",
            "raised 1",
            "1 10 Alpha 12.5",
            "2 20 beta  20.5",
            "3 30 GAMMA 30.5"
        );
    }

    [Test]
    public async Task A_parameter_is_stored_by_the_update_of_a_conflict()
    {
        await AssertBoth(
            async session =>
            {
                await session.PutItem(1, (short)11, (byte)3);

                return [.. Rows(await session.HeldItems().ToListAsync())];
            },
            "1 11 Alpha 13.5",
            "2 20 beta  20.5",
            "3 30 GAMMA 30.5"
        );
    }

    [Test]
    public async Task A_parameter_is_compared_with_texts()
    {
        await AssertBoth(
            async session =>
                [
                    Ids(await session.ItemsContaining('a').ToListAsync()),
                    Ids(await session.ItemsNamed("BETA").ToListAsync()),
                ],
            "1,2",
            "2"
        );
    }

    // Both databases start with the same three rows.
    private static async Task AssertBoth(
        Func<ISession, Task<IReadOnlyList<string>>> scenario,
        params string[] expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await session.AddItem(1, 10, "Alpha", 10.5m);
            await session.AddItem(2, 20, "beta ", 20.5m);
            await session.AddItem(3, 30, "GAMMA", 30.5m);

            return await scenario(session);
        });

        await Assert.That(string.Join(" | ", postgres)).IsEqualTo(string.Join(" | ", expected));
        await Assert.That(string.Join(" | ", sqlite)).IsEqualTo(string.Join(" | ", expected));
    }

    private static string Ids(IEnumerable<Item> items) => string.Join(",", items.Select(x => x.Id));

    private static IEnumerable<string> Rows(IEnumerable<Item> items) =>
        items.Select(x =>
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{x.Id} {x.N} {x.S} {x.Price:0.0}"
            )
        );
}
