using Goodb.Providers.ConformanceTests.Schema.Grouping;
using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 087 (#125): <c>sum(c.orders.each.total)</c> on PostgreSQL and SQLite.</summary>
public sealed class EachFormConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_short_form_gives_what_the_long_one_does(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.EachTotals(least: 0m).ToListAsync();

        var written = rows.OrderBy(x => x.Id)
            .Select(x =>
                FormattableString.Invariant(
                    $"{x.Id} {x.Spent:0.##} {x.Twice:0.##} {x.Mean:0.####} {x.Units} {x.Least:0.##} {x.LastCode} {x.Weight} {x.Heaviest} {x.OfCoded:0.##}"
                )
            );

        // Cyd has no order; no order has a weight; order 5 of Ada has no code.
        await Assert
            .That(string.Join("|", written))
            .IsEqualTo(
                "1 30.7 61.4 7.675 2.75 0.1 B 0  30.6"
                    + "|2 100 200 100 4 100 Z 0  100"
                    + "|3 0 0     0  0"
            );

        await Assert.That(rows.All(x => x.OfPriced == x.LongSpent)).IsTrue();

        await Assert
            .That(rows.Select(x => (x.Spent, x.Mean, x.Least)))
            .IsEquivalentTo(rows.Select(x => (x.LongSpent, x.LongMean, x.LongLeast)));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_short_form_filters_and_orders_the_rows(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.EachTotals(least: 30.7m).ToListAsync();

        await Assert.That(string.Join(",", rows.Select(x => x.Id))).IsEqualTo("2,1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_short_form_reads_the_rows_of_a_group(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That((await session.EachByStatus(least: 0m)).Count).IsEqualTo(0);

        await SeedSalesAsync(session);

        var all = await session.EachByStatus(least: 0m);

        var written = all.Select(x =>
            FormattableString.Invariant(
                $"{x.Status} {x.Total:0.##} {x.LongTotal:0.##} {x.Mean:0.##} {x.Units} {x.LastTag}"
            )
        );

        await Assert
            .That(string.Join("|", written))
            .IsEqualTo("paid 10.5 10.5 5.25 3 web|draft 80 80 80 4 ");

        var large = await session.EachByStatus(least: 50m);

        await Assert.That(large.Select(x => x.Status)).IsEquivalentTo(["draft"]);
    }

    private static async Task SeedSalesAsync(Goodb.Abstractions.Sessions.ISession session)
    {
        var day = new DateOnly(2026, 3, 1);
        var moment = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

        await session.AddGroupingShop(1, "north");
        await session.AddGroupingBuyer(10, "ada");
        await session.AddGroupingCurrency("USD", 1.0m);

        await session.AddGroupingSale(
            1,
            1,
            10,
            "USD",
            null,
            "paid",
            0.5m,
            1,
            null,
            null,
            day,
            moment
        );

        await session.AddGroupingSale(
            2,
            1,
            10,
            "USD",
            null,
            "paid",
            10m,
            2,
            null,
            "web",
            day,
            moment
        );

        await session.AddGroupingSale(
            3,
            1,
            10,
            "USD",
            null,
            "draft",
            80m,
            4,
            null,
            null,
            day,
            moment
        );
    }
}
