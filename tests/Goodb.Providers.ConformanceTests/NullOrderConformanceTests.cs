using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Catalog;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A missing key sorts as in C# <c>OrderBy</c> on every provider: first when ascending, last when descending
/// (016, FR-027).
/// </summary>
public sealed class NullOrderConformanceTests
{
    private const string Ascending = "b,d,c,a,e";

    private const string Descending = "e,a,c,b,d";

    private static readonly (string Name, int? Rank)[] Crates =
    [
        ("a", 2),
        ("b", null),
        ("c", 1),
        ("d", null),
        ("e", 3),
    ];

    [Test]
    public async Task The_expected_orders_are_those_of_linq()
    {
        var ascending = Crates.OrderBy(x => x.Rank).ThenBy(x => x.Name).Select(x => x.Name);

        var descending = Crates
            .OrderByDescending(x => x.Rank)
            .ThenBy(x => x.Name)
            .Select(x => x.Name);

        await Assert.That(string.Join(",", ascending)).IsEqualTo(Ascending);
        await Assert.That(string.Join(",", descending)).IsEqualTo(Descending);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_of_entities_puts_null_where_linq_does(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.CratesAscending().Select(x => x.Name), Ascending);
        await Expect(session.CratesDescending().Select(x => x.Name), Descending);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shape_and_a_composition_put_null_where_linq_does(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.CrateShapesAscending().Select(x => x.Name), Ascending);
        await Expect(session.CrateShapesDescending().Select(x => x.Name), Descending);
        await Expect(session.CrateRanksAscending().Select(x => x.Title), Ascending);
        await Expect(session.CrateRanksDescending().Select(x => x.Title), Descending);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Pages_over_null_keys_follow_the_same_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.CratePageAscending(0, 2).Select(x => x.Name), "b,d");
        await Expect(session.CratePageAscending(1, 3).Select(x => x.Name), "d,c,a");
        await Expect(session.CratePageDescending(0, 2).Select(x => x.Name), "e,a");
        await Expect(session.CratePageDescending(2, 3).Select(x => x.Name), "c,b,d");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Pages_of_a_shape_with_a_collection_follow_the_same_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await SeedAsync(session);

        await Expect(session.CrateShapePageAscending(0, 3).Select(x => x.Name), "b,d,c");
        await Expect(session.CrateShapePageAscending(1, 3).Select(x => x.Name), "d,c,a");
        await Expect(session.CrateShapePageDescending(0, 4).Select(x => x.Name), "e,a,c,b");
        await Expect(session.CrateShapePageDescending(3, 2).Select(x => x.Name), "b,d");
    }

    // Every crate holds one item, so that a shape has a collection to read.
    private static async Task SeedAsync(ISession session)
    {
        foreach (var (name, rank) in Crates)
        {
            var id = Guid.NewGuid();
            await session.CreateCrate(id, name);
            await session.CreateCrateItem(Guid.NewGuid(), name + "-item", id);

            if (rank is { } value)
            {
                await session.RankCrate(id, value);
            }
        }
    }

    private static async Task Expect(IAsyncEnumerable<string> names, string expected) =>
        await Assert.That(string.Join(",", await names.ToListAsync())).IsEqualTo(expected);
}
