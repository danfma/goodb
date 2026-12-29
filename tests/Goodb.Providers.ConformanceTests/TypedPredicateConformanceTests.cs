using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Calendar;
using Goodb.Providers.ConformanceTests.Schema.Crm;
using Goodb.Providers.ConformanceTests.Schema.Money;
using Goodb.Providers.ConformanceTests.Schema.Sales;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The predicate expressions over the values that SQLite stores as text, and over entities that two modules call
/// the same. The texts of the prices order otherwise than their numbers, so a comparison of texts would show.
/// </summary>
public sealed class TypedPredicateConformanceTests
{
    private static readonly DateTime Ten = new(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Noon = new(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public async Task Decimal_lists_compare_by_value()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await AddPricedProducts(session);

                return
                [
                    await Ids(session.PricedIn([9m, 10.50m, 1000.5m])),
                    await Ids(session.PricedOutside([9m, 10.50m, 1000.5m])),
                    await Ids(session.PricedInLiterals()),
                    await Ids(session.PricedIn([])),
                    await Ids(session.StockedIn([999.0m, 5m])),
                    await Ids(session.PricedInCounts([9, 2])),
                ];
            },
            "1 2 4",
            "3",
            "3 4",
            "",
            "2 4",
            "1 3"
        );
    }

    [Test]
    public async Task Conditional_bounds_on_a_decimal_compare_by_value()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await AddPricedProducts(session);

                return
                [
                    await Ids(session.PriceBetween()),
                    await Ids(session.PriceBetween(min: 10m)),
                    await Ids(session.PriceBetween(max: 9.0m)),
                    await Ids(session.PriceBetween(min: 3m, max: 1000m)),
                ];
            },
            "3 1 4 2",
            "4 2",
            "3 1",
            "1 4"
        );
    }

    [Test]
    public async Task A_page_ordered_by_a_decimal_holds_the_rows_of_that_order()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await AddPricedProducts(session);
                var shapes = await session.PricePageWithItems(1, 2).ToListAsync();

                return
                [
                    await Ids(session.PricePage(0, 2)),
                    await Ids(session.PricePage(2, 2)),
                    string.Join(' ', shapes.Select(x => $"{x.Id}:{x.Items.Count}")),
                ];
            },
            "2 4",
            "1 3",
            "4:1 1:1"
        );
    }

    [Test]
    public async Task A_decimal_compared_with_an_int_keeps_its_numeric_order_on_either_side()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await AddPricedProducts(session);

                return
                [
                    // Columns: the stock is 999 for the products 2 and 4, and 0 for the others.
                    await Ids(session.PricedUnderStock()),
                    await Ids(session.StockUnderPrice()),
                    // Bound values, which no column converts.
                    await Ids(session.PricedWhenCountIsBelow(3, 2.5m)),
                    await Ids(session.PricedWhenCountIsBelow(2, 2.5m)),
                    await Ids(session.PricedWhenLimitIsAbove(3, 2.5m)),
                    await Ids(session.PricedWhenLimitIsAbove(2, 2.5m)),
                    await Ids(session.PricedWhenCountIsListed(2, [2.0m, 7m])),
                    await Ids(session.PricedWhenCountIsListed(3, [2.0m])),
                    await Ids(session.PricedWhenLimitIsListed(2.0m, [2, 3])),
                    await Ids(session.PricedWhenLimitIsListed(2.5m, [2])),
                    await Ids(session.PricedWhenThreeIsBelow()),
                    await Ids(session.PricedWhenOneIsBelow()),
                    // Parentheses change nothing.
                    await Ids(session.PricedWhenGroupedCountIsBelow(3, 2.5m)),
                    await Ids(session.PricedWhenGroupedThreeIsBelow()),
                    await Ids(session.PricedWhenGroupedCountIsListed(2, [2.0m])),
                    await Ids(session.PricedWhenGroupedOneIsWritten(2.0m)),
                ];
            },
            "4",
            "1 2 3",
            "",
            "1 2 3 4",
            "",
            "1 2 3 4",
            "1 2 3 4",
            "",
            "1 2 3 4",
            "",
            "",
            "1 2 3 4",
            "",
            "",
            "1 2 3 4",
            "1 2 3 4"
        );
    }

    [Test]
    public async Task Update_and_delete_filter_a_decimal_through_a_relationship()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await AddPricedProducts(session);
                var updated = await session.CostItemsOfProductsAbove(10m, 7m);
                var costs = await ItemCosts(session);
                var deleted = await session.DeleteItemsOfProductsBelow(10m);

                return [$"{updated}", costs, $"{deleted}", await ItemCosts(session)];
            },
            "2",
            "1 7 1 7",
            "2",
            "- 7 - 7"
        );
    }

    [Test]
    public async Task DateTime_lists_compare_instants()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await AddMeetings(session);

                return
                [
                    await Ids(session.MeetingsAtAny([Ten.ToLocalTime(), Noon])),
                    await Ids(session.MeetingsAtNone([Ten.ToLocalTime(), Noon])),
                    await Ids(session.MeetingsAtAny([])),
                    await Ids(session.MeetingsOfHostsSinceAny([Noon.ToLocalTime()])),
                    $"{await session.AddHostAndCancel(3, Ten, [Noon.ToLocalTime()])}",
                    await Ids(session.MeetingsAtNone([])),
                ];
            },
            "1 2",
            "3",
            "",
            "2 3",
            "1",
            "1 3"
        );
    }

    [Test]
    public async Task An_unspecified_element_of_a_DateTime_list_is_refused_before_anything_runs()
    {
        var unspecified = new DateTime(2024, 1, 1, 12, 0, 0);

        await AssertSameOnBoth(
            async session =>
            {
                var refusals = new List<string>
                {
                    await Refusal(async () =>
                        await session.MeetingsAtAny([Ten, unspecified]).ToListAsync()
                    ),
                };

                await using (var transaction = await session.BeginTransactionAsync())
                {
                    refusals.Add(
                        await Refusal(async () =>
                            await session.AddHostAndCancel(3, Ten, [Ten, unspecified])
                        )
                    );

                    await transaction.CommitAsync();
                }

                refusals.Add((await session.GetAsync(new HostKey(3))) is null ? "no host" : "host");

                return refusals;
            },
            "refused",
            "refused",
            "no host"
        );
    }

    [Test]
    public async Task A_navigated_filter_stays_in_the_module_of_its_unit()
    {
        var salesCustomer = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
        var salesOrder = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
        var otherCustomer = Guid.Parse("2c1f0e52-3a6f-4a0f-9a8e-0d0c6a1b2c3d");

        await AssertSameOnBoth(
            async session =>
            {
                await session.AddSalesOrder(1, "ann", 10);
                await session.AddSalesOrder(2, "bob", 11);
                await session.AddCrmOrder(salesCustomer, "ann", salesOrder);
                await session.AddCrmCustomer(otherCustomer, "cid", 3);

                var movedInCrm = await session.MoveCrmOrdersOf("ann", otherCustomer);
                var movedInSales = await session.MoveSalesOrdersOf("ann", 2);
                var afterMoves = await Buyers(session);
                var deletedInSales = await session.DeleteSalesOrdersOf("bob");
                var afterSales = await Buyers(session);
                var deletedInCrm = await session.DeleteCrmOrdersOf("cid");

                return
                [
                    $"{movedInCrm} {movedInSales}",
                    afterMoves,
                    $"{deletedInSales}",
                    afterSales,
                    $"{deletedInCrm}",
                    await Buyers(session),
                ];
            },
            "1 1",
            "sales 0 2, crm 1",
            "2",
            "sales 0 0, crm 1",
            "1",
            "sales 0 0, crm 0"
        );
    }

    // Products 1 to 4 cost 9, 1000.5, 2 and 10.5, each with one item of cost 1; the stock is 999 from 10.5 up.
    private static async Task AddPricedProducts(ISession session)
    {
        decimal[] prices = [9m, 1000.5m, 2m, 10.5m];

        for (var i = 0; i < prices.Length; i++)
        {
            await session.AddProduct(i + 1, prices[i]);
            await session.AddItem(i + 1, i + 1, 1m);
        }

        await session.Reprice(10.5m);
    }

    private static async Task AddMeetings(ISession session)
    {
        await session.AddHost(1, Ten);
        await session.AddHost(2, Noon);
        await session.AddMeeting(1, Ten, 1);
        await session.AddMeeting(2, Noon, 2);
        await session.AddMeeting(3, Noon.AddHours(1), 2);
    }

    // The cost of the item of each product, or '-' where it is gone.
    private static async Task<string> ItemCosts(ISession session)
    {
        var costs = new List<string>();

        for (var product = 1; product <= 4; product++)
        {
            var row = (await session.ProductItems(product).ToListAsync()).Single();

            costs.Add(
                row.Items.Count == 0
                    ? "-"
                    : row.Items.First().Cost.ToString("G29", CultureInfo.InvariantCulture)
            );
        }

        return string.Join(' ', costs);
    }

    private static async Task<string> Buyers(ISession session)
    {
        var ann = await session.SalesOrdersOf("ann").ToListAsync();
        var bob = await session.SalesOrdersOf("bob").ToListAsync();
        var crm = new[] { "ann", "cid" };
        var crmOrders = 0;

        foreach (var name in crm)
        {
            crmOrders += (await session.CrmOrdersOf(name).ToListAsync()).Count;
        }

        return $"sales {ann.Count} {bob.Count}, crm {crmOrders}";
    }

    private static async Task<string> Ids(IAsyncEnumerable<Product> products) =>
        string.Join(' ', (await products.ToListAsync()).Select(x => x.Id));

    private static async Task<string> Ids(IAsyncEnumerable<Meeting> meetings) =>
        string.Join(' ', (await meetings.ToListAsync()).Select(x => x.Id));

    private static async Task<string> Refusal(Func<Task> action)
    {
        try
        {
            await action();

            return "accepted";
        }
        catch (ArgumentException exception)
            when (exception.Message.Contains("DateTime.SpecifyKind", StringComparison.Ordinal))
        {
            return "refused";
        }
    }

    private static async Task AssertSameOnBoth(
        Func<ISession, Task<IReadOnlyList<string>>> scenario,
        params string[] expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            return await scenario(session);
        });

        await Assert.That(string.Join('\n', postgres)).IsEqualTo(string.Join('\n', expected));
        await Assert.That(string.Join('\n', sqlite)).IsEqualTo(string.Join('\n', postgres));
    }
}
