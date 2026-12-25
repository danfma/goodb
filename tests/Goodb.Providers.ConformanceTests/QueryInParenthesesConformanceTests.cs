using System.Text.RegularExpressions;
using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A query in parentheses as a member of a result (026), on every provider.</summary>
public sealed class QueryInParenthesesConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_row_has_its_own_ordered_page_of_elements(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.RecentOrders(3).ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        $"{x.Name} recent={string.Join(",", x.Recent.Select(o => FormattableString.Invariant($"{o.Id}@{o.Day.Month}:{o.Total:0.##}")))}"
                        + $" codes={string.Join(",", x.Codes)}"
                        + $" costs={string.Join(",", x.Costs.Select(o => FormattableString.Invariant($"{o.Id}:{o.Cost:0.##}:{o.Owner}")))}"
                    )
                )
            )
            .IsEqualTo(
                "ada recent=5@4:0.1,3@3:0.3 codes=A,A,B costs=1:10.1:ada,2:40.4:ada,3:0.9:ada,5:0.5:ada"
                    + "|bob recent=4@1:100 codes=Z costs=4:400:bob"
                    + "|cyd recent= codes= costs="
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_shape_and_a_named_collection_are_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.ShapedOrders().ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        $"{x.Name} {string.Join(",", x.Big.Select(t => FormattableString.Invariant($"{t:0.##}")))}"
                        + $" {x.Same.Count}"
                        + $" {string.Join(",", x.First.Select(o => $"{o.Id}:{o.Code}:{o.Customer.Name}"))}"
                    )
                )
            )
            .IsEqualTo("ada 10.1,20.2 2 1:A:ada|bob 100 1 4:Z:bob|cyd  0 ");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Distinct_values_and_queries_over_an_entity_are_read(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.DistinctCodes().ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        $"{x.Id} {string.Join(",", x.Codes)}"
                        + $" {string.Join(",", x.All.Select(t => FormattableString.Invariant($"{t:0.##}")))}"
                        + $" {string.Join(",", x.Peers.Order())}"
                    )
                )
            )
            .IsEqualTo("1 B,A 10.1 5|2 Z 10.1 4|3  10.1 ");
    }

    // Three customers exist. The page holds two, so each collection of their orders is read twice (016, FR-021).
    [Test]
    public async Task Only_the_elements_of_the_page_are_read()
    {
        await using var harness = await ProviderHarness.CreateExplainingPostgresAsync();
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var page = await session.RecentOrders(2).ToListAsync();
        await Assert.That(page.Count).IsEqualTo(2);

        var reads = await OrderReadsAsync(harness);

        await Assert.That(reads).IsEqualTo("2,2,2");
    }

    // The server may log the plan a moment after it returns the rows.
    private static async Task<string> OrderReadsAsync(ProviderHarness harness)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var log = await harness.ServerLogAsync();

            var loops = Regex
                .Matches(
                    log,
                    @"Scan[^\n]* on ""order"" o(?:_\d+)? [^\n]*\(actual [^\n)]*loops=(\d+)\)"
                )
                .Select(x => x.Groups[1].Value)
                .ToList();

            if (loops.Count > 0)
            {
                return string.Join(",", loops);
            }

            await Task.Delay(100);
        }

        return "no plan logged";
    }
}
