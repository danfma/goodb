using System.Globalization;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Warehouse;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>Decimal</c> arithmetic gives the same digits on both databases (025 FR-007).</summary>
public sealed class DecimalArithmeticConformanceTests
{
    [Test]
    [Arguments("0.1", "3", "0.3")]
    [Arguments("12345678901234567.89", "1.000000000001", "12345678901246913.56890123457")]
    [Arguments("0.1234567890123456789", "-9.87654321", "-1.219326311248285321112635269")]
    [Arguments("79228162514264337593543950335", "1", "79228162514264337593543950335")]
    public async Task A_product_keeps_its_digits(string price, string factor, string expected) =>
        await AssertSameOnBoth(
            price,
            async session => (await session.MultiplyPrice(1, Number(factor)))!.Value,
            expected
        );

    [Test]
    [Arguments("1", "3", "0.333333333333")]
    [Arguments("2", "3", "0.666666666667")]
    [Arguments("-2", "3", "-0.666666666667")]
    [Arguments("2", "-3", "-0.666666666667")]
    [Arguments("0.000000000001", "2", "0.000000000001")]
    [Arguments("-0.000000000001", "2", "-0.000000000001")]
    [Arguments("0.000000000001", "2.0000000000000000000001", "0")]
    [Arguments("12345678901234.5", "0.7", "17636684144620.714285714286")]
    [Arguments("1", "7000000000", "0.000000000143")]
    [Arguments("10", "4", "2.5")]
    public async Task A_quotient_has_twelve_places(string price, string divisor, string expected) =>
        await AssertSameOnBoth(
            price,
            async session => (await session.DividePrice(1, Number(divisor)))!.Value,
            expected
        );

    [Test]
    [Arguments("10.5", "3", "1.5")]
    [Arguments("-10.5", "3", "-1.5")]
    [Arguments("10.5", "-3", "1.5")]
    [Arguments("12345678901234567890.123456790", "0.000000007", "0.000000001")]
    public async Task A_remainder_takes_the_sign_of_the_dividend(
        string price,
        string divisor,
        string expected
    ) =>
        await AssertSameOnBoth(
            price,
            async session => (await session.RemainderPrice(1, Number(divisor)))!.Value,
            expected
        );

    [Test]
    public async Task A_combination_of_operators_agrees() =>
        // -10 - 10/4 + 4*10 - (10+1)*2
        await AssertSameOnBoth(
            "10",
            async session => (await session.CombinePrice(1, 4))!.Value,
            "5.5"
        );

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_computed_decimal_is_compared_by_its_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAsync(session, id: 1, price: 1m, stock: 9);
        await AddAsync(session, id: 2, price: 2m, stock: 10);
        await AddAsync(session, id: 3, price: 100m, stock: 1);

        await Assert.That(await Ids(session.BinsPricedAbove(19.5m))).IsEqualTo("2,3");
        await Assert.That(await Ids(session.BinsPricedAbove(100m))).IsEqualTo("");
        await Assert.That(await Ids(session.BinsAtThird(0.666666666667m))).IsEqualTo("2");
        await Assert.That(await Ids(session.BinsOverComputed(1))).IsEqualTo("1,2");
    }

    private static async Task AssertSameOnBoth(
        string price,
        Func<ISession, Task<decimal>> change,
        string expected
    )
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await AddAsync(session, id: 1, Number(price), stock: 1);
            var changed = await change(session);
            var stored = (await session.BinById(1).ToListAsync()).Single().Price;

            return [Written(changed), Written(stored)];
        });

        var written = Written(Number(expected));

        await Assert.That(string.Join(" ", postgres)).IsEqualTo($"{written} {written}");
        await Assert.That(string.Join(" ", sqlite)).IsEqualTo($"{written} {written}");
    }

    private static async Task AddAsync(ISession session, int id, decimal price, int stock) =>
        await session.AddBin(
            id,
            name: "bin",
            stock,
            reserved: 0,
            small: 0,
            tiny: 0,
            big: 0,
            ratio: 0,
            weight: 0,
            price
        );

    private static async Task<string> Ids(IAsyncEnumerable<Bin> bins) =>
        string.Join(",", (await bins.ToListAsync()).Select(x => x.Id));

    private static decimal Number(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

    // Without the trailing zeros, which differ with the scale of a result and say nothing about its value.
    private static string Written(decimal value) =>
        value.ToString("0.############################", CultureInfo.InvariantCulture);
}
