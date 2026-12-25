using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>let</c>, and clauses that apply in the order they are read (026), on every provider.</summary>
public sealed class LetConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_distinct_result_over_a_page_has_its_own_order(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.OwnersOfTheFirstOrders().ToListAsync();

        await Assert.That(string.Join(",", rows.Select(x => x.Owner))).IsEqualTo("2,1");

        var tied = await session.FirstOrdersByOwner().ToListAsync();

        await Assert.That(string.Join(",", tied.Select(x => x.Id))).IsEqualTo("5,3,2,4");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_distinct_result_is_ordered_by_a_value_it_computes(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var scaled = await session.DistinctScaledQuantities(2).ToListAsync();
        var from = await session.DistinctScaledQuantitiesFrom(2, 3).ToListAsync();
        var every = await session.DistinctScaledQuantitiesFrom(2, null).ToListAsync();
        var values = await session.DistinctOrderValues().ToListAsync();
        var codes = await session.DistinctOrderCodes().ToListAsync();
        var counts = await session.DistinctOrderCounts().ToListAsync();
        var largest = await session.LargestQuantitiesByOwner(2).ToListAsync();

        await Assert.That(string.Join(",", scaled.Select(x => x.Scaled))).IsEqualTo("10,8,6,4,2");
        await Assert.That(string.Join(",", from.Select(x => x.Scaled))).IsEqualTo("10,8,6");
        await Assert.That(string.Join(",", every.Select(x => x.Scaled))).IsEqualTo("10,8,6,4,2");
        await Assert
            .That(values.Select(x => x.Value).SequenceEqual([1m, 3m, 101m, 202m, 1000m]))
            .IsTrue();
        await Assert.That(string.Join(",", codes.Select(x => x.Code))).IsEqualTo("-,A,B,Z");
        await Assert.That(string.Join(",", counts.Select(x => x.Count))).IsEqualTo("3,1,0");
        await Assert
            .That(string.Join(",", largest.Select(x => $"{x.Owner}:{x.Scaled}")))
            .IsEqualTo("1:10,1:6,1:4,2:8");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_is_used_in_every_later_clause(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.PricedOrders(factor: 2m, least: 1m).ToListAsync();

        await Assert
            .That(
                string.Join(
                    ";",
                    rows.Select(x =>
                        FormattableString.Invariant($"{x.Id}:{x.Gross:0.##}:{x.Again:0.##}")
                    )
                )
            )
            .IsEqualTo("4:200:400;2:40.4:80.8;1:20.2:40.4");

        var page = await session.PricedPage(factor: 3m, take: 2).ToListAsync();

        await Assert
            .That(
                string.Join(
                    ";",
                    page.Select(x => FormattableString.Invariant($"{x.Id}:{x.Gross:0.##}"))
                )
            )
            .IsEqualTo("4:300;2:60.6");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_clock_of_the_database_is_named_and_aggregated(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        var before = DateTimeOffset.UtcNow.AddMinutes(-5);

        var rows = await session.OrdersBeforeNow().ToListAsync();

        await Assert.That(string.Join(",", rows.Select(x => x.Id))).IsEqualTo("1,2,3,4,5");
        await Assert.That(rows.All(x => x.First == x.Again && x.First > before)).IsTrue();

        var latest = await session.LatestClockOfOrders().ToListAsync();

        await Assert.That(string.Join(",", latest.Select(x => x.Id))).IsEqualTo("1,1,1,1,2");
        await Assert.That(latest.All(x => x.Latest > before)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_constant_of_a_named_collection_is_read_at_every_use(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        foreach (var least in new int?[] { null, 1 })
        {
            var rows = await session.CountedByCode(least).ToListAsync();

            await Assert
                .That(
                    string.Join(
                        ";",
                        rows.Select(x =>
                            FormattableString.Invariant(
                                $"{x.Id}:{x.Count}:{x.Total:0.##}:{x.Again}"
                            )
                        )
                    )
                )
                .IsEqualTo("1:2:10.4:2");
        }

        await Assert.That(await session.CountedByCode(2).ToListAsync()).IsEmpty();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_after_a_condition_is_computed_for_the_rows_it_keeps(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);
        await session.AddOrder(6, 2, 5m, 0, new DateOnly(2026, 5, 1), "Z");

        var rows = await session.Ratios().ToListAsync();

        await Assert.That(string.Join(",", rows.Select(x => x.Id))).IsEqualTo("1,2,3,4,5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_is_made_of_earlier_ones(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.Chained(8).ToListAsync();

        await Assert
            .That(
                string.Join(";", rows.Select(x => $"{x.Id}:{x.Twice}:{x.Sum}:{x.Label}:{x.Size}"))
            )
            .IsEqualTo("3:6:18:A:1;4:8:24:Z:1;5:10:30:none:4");

        var owners = await session.NamesOfOwners().ToListAsync();

        await Assert
            .That(string.Join(";", owners.Select(x => $"{x.Id}:{x.Owner}:{x.Shout}")))
            .IsEqualTo("1:ada:ADA;2:ada:ADA;3:ada:ADA;5:ada:ADA");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_clause_after_a_page_applies_to_the_page(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        // The three biggest are 4, 2 and 1; of those with more than one item, the cheapest first.
        var orders = await session.CheapestOfTheBiggest(biggest: 3, over: 1).ToListAsync();

        await Assert.That(string.Join(",", orders.Select(x => x.Id))).IsEqualTo("2,4");

        var hers = await session.FilteredPage(4).ToListAsync();

        await Assert.That(string.Join(",", hers.Select(x => x.Id))).IsEqualTo("1,2,3");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_query_at_the_limits_of_nesting_runs(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.AtTheLimits().ToListAsync();

        await Assert
            .That(string.Join(";", rows.Select(x => $"{x.Id}:{x.Last}")))
            .IsEqualTo("1:2;2:3;3:4;4:5;5:6");
    }
}
