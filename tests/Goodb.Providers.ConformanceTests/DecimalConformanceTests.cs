using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Money;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A <c>Decimal</c> compares, sorts and is unique by its numeric value on both databases.</summary>
public sealed class DecimalConformanceTests
{
    // Inserted in this order, with the ids 1, 2, 3...
    private static readonly decimal[] Prices = [3.0m, 18.0m, 100m, 2.50m, -5m, -10m];

    [Test]
    public async Task Filters_and_order_are_numeric()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await AddProducts(session, Prices);

                return
                [
                    await Values(session.ProductsByPrice()),
                    await Values(session.ProductsByPriceDown()),
                    await Values(session.Above(3.0m)),
                    await Values(session.AtLeast(3m)),
                    await Values(session.Below(3.00m)),
                    await Values(session.AtMost(3m)),
                    await Values(session.Priced(2.5m)),
                    await Values(session.NotPriced(18m)),
                    await Values(session.SearchProducts(3m)),
                    await Values(session.SearchProducts()),
                ];
            },
            "-10 -5 2.5 3 18 100",
            "100 18 3 2.5 -5 -10",
            "18 100",
            "3 18 100",
            "-10 -5 2.5",
            "-10 -5 2.5 3",
            "2.5",
            "-10 -5 2.5 3 100",
            "18 100",
            "-10 -5 2.5 3 18 100"
        );
    }

    [Test]
    public async Task Every_digit_of_a_decimal_takes_part()
    {
        decimal[] prices =
        [
            12345678901234567890.2m,
            decimal.MaxValue,
            0.1234567890123456789012345678m,
            12345678901234567890.1m,
            decimal.MinValue,
            0.1234567890123456789012345677m,
            9m,
        ];

        await AssertSameOnBoth(
            async session =>
            {
                await AddProducts(session, prices);

                return
                [
                    await Ids(session.ProductsByPrice()),
                    await Ids(session.Above(12345678901234567890.1m)),
                    await Ids(session.AtMost(0.1234567890123456789012345677m)),
                ];
            },
            "5 6 3 7 4 1 2",
            "1 2",
            "5 6"
        );
    }

    [Test]
    public async Task Writes_touch_the_rows_the_numbers_say()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await AddProducts(session, 3.0m, 18.0m, 100m);

                var repriced = await session.Reprice(20m);

                var marked = string.Join(
                    ' ',
                    (await session.ProductsByPrice().ToListAsync())
                        .Where(x => x.Stock == 999)
                        .Select(x => x.Id)
                );

                var purged = await session.PurgeCheaper(20m);

                return
                [
                    $"{repriced}: {marked}",
                    $"{purged}: {await Ids(session.ProductsByPrice())}",
                ];
            },
            "1: 3",
            "2: 3"
        );
    }

    [Test]
    public async Task Relationships_compare_and_sort_numerically()
    {
        await AssertSameOnBoth(
            async session =>
            {
                await AddProducts(session, 9m, 10m, 100m);
                await session.AddItem(1, 3, 20m);
                await session.AddItem(2, 2, 100m);
                await session.AddItem(3, 1, 3m);
                await session.AddItem(4, 3, 9m);
                await session.AddTariff(1.50m, "standard");
                await session.AddRate(1, 1.5m);

                var shapes = await session.ItemsOfProductsAbove(9.5m).ToListAsync();
                var composed = await session.ItemPricesAbove(9m).ToListAsync();
                var items = (await session.ProductItems(3).ToListAsync()).Single().Items;

                return
                [
                    string.Join(' ', shapes.Select(x => x.Id)),
                    string.Join(' ', composed.Select(x => $"{x.Id}:{Text(x.Price)}")),
                    string.Join(' ', items.Select(x => x.Cost).Order().Select(Text)),
                    (await session.RateCard(1).ToListAsync()).Single().Tariff.Label,
                    (await session.GetAsync(new TariffKey(1.500m)))!.Label,
                ];
            },
            "4 1 2",
            "1:100 2:10",
            "9 20",
            "standard",
            "standard"
        );
    }

    [Test]
    public async Task One_number_cannot_be_stored_twice_however_it_is_spelled()
    {
        await AssertSameOnBoth(
            async session =>
                [
                    await Outcome(async () => await session.AddLedger(1, 1.0m)),
                    await Outcome(async () => await session.AddLedger(2, 1.00m)),
                    await Outcome(async () => await session.AddLedgerLiteral(3)),
                    await Outcome(async () => await session.AddLedger(4, 2.5m)),
                    await Outcome(async () => await session.AddLedgerQuoted(5)),
                    await Outcome(async () => await session.AddLedger(6, 0m)),
                    await Outcome(async () => await session.AddLedger(7, -0.0m)),
                    await Outcome(async () => await session.AddTariff(7m, "a")),
                    await Outcome(async () => await session.AddTariff(7.000m, "b")),
                    await Outcome(async () => await session.AddLedgerPrecise(8)),
                    await Outcome(async () =>
                        await session.AddLedger(9, 0.1234567890123456789012345678m)
                    ),
                    string.Join(
                        ' ',
                        (
                            await session.LedgerOf(0.1234567890123456789012345678m).ToListAsync()
                        ).Select(x => x.Id)
                    ),
                ],
            "stored",
            "rejected",
            "rejected",
            "stored",
            "rejected",
            "stored",
            "rejected",
            "stored",
            "rejected",
            "stored",
            "rejected",
            "8"
        );
    }

    [Test]
    public async Task Check_constraints_compare_numerically()
    {
        const decimal largest = 12345678901234567890.5m;

        await AssertSameOnBoth(
            async session =>
                [
                    await Outcome(async () => await session.AddLimit(1, 9m, largest, 9m, 10m)),
                    await Outcome(async () => await session.AddLimit(2, 100.0m, 1m, -5m, -1m)),
                    await Outcome(async () => await session.AddLimit(3, 100.1m, 1m, 1m, 1m)),
                    await Outcome(async () => await session.AddLimit(4, -0.5m, 1m, 1m, 1m)),
                    await Outcome(async () =>
                        await session.AddLimit(5, 1m, largest + 0.1m, 1m, 1m)
                    ),
                    await Outcome(async () => await session.AddLimit(6, 1m, 1m, 10m, 9m)),
                    await Outcome(async () => await session.AddLimit(7, 1m, 1m, 7.00m, 9m)),
                    await Outcome(async () =>
                        await session.AddLimit(8, 1m, 0.1234567890123456789m, 1m, 1m)
                    ),
                ],
            "stored",
            "stored",
            "rejected",
            "rejected",
            "rejected",
            "rejected",
            "rejected",
            "rejected"
        );
    }

    [Test]
    public async Task Negative_bound_keeps_every_digit()
    {
        await AssertSameOnBoth(
            async session =>
                [
                    await Outcome(async () => await session.AddDebt(1, -12345678901234567.89m)),
                    await Outcome(async () => await session.AddDebt(2, -12345678901234567.90m)),
                    await Outcome(async () => await session.AddDebt(3, -6m)),
                    await Outcome(async () => await session.AddDebt(4, -4m)),
                ],
            "stored",
            "rejected",
            "stored",
            "rejected"
        );
    }

    [Test]
    public async Task Bound_of_an_expression_is_still_enforced()
    {
        await AssertSameOnBoth(
            async session =>
                [
                    await Outcome(async () => await session.AddBudget(1, 5m, 1m)),
                    await Outcome(async () =>
                        await session.AddBudget(2, 99999999999999999999999m, 0m)
                    ),
                ],
            "stored",
            "rejected"
        );
    }

    private static async Task AddProducts(ISession session, params decimal[] prices)
    {
        for (var i = 0; i < prices.Length; i++)
        {
            await session.AddProduct(i + 1, prices[i]);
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

    // PostgreSQL keeps the scale a number was written with, SQLite's driver does not.
    private static string Text(decimal value) =>
        value.ToString("G29", CultureInfo.InvariantCulture);

    private static async Task<string> Values(IAsyncEnumerable<Product> products) =>
        string.Join(' ', (await products.ToListAsync()).Select(x => Text(x.Price)));

    private static async Task<string> Ids(IAsyncEnumerable<Product> products) =>
        string.Join(' ', (await products.ToListAsync()).Select(x => x.Id));

    private static async Task<string> Outcome(Func<Task> action)
    {
        try
        {
            await action();

            return "stored";
        }
        catch (System.Data.Common.DbException)
        {
            return "rejected";
        }
    }
}
