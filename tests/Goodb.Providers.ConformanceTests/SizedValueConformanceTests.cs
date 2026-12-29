using Goodb.Providers.ConformanceTests.Schema.SizedValues;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>079: what a size refuses, and what a forced column type does.</summary>
public sealed class SizedValueConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_within_the_size_is_kept_as_it_is(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddPriced(1, "abcdefgh", 999.990m, 1.1234m);

        var read = (await session.PricedOf(1)).Single();

        await Assert.That(read.Name).IsEqualTo("abcdefgh");
        await Assert.That(read.Price).IsEqualTo(999.99m);
        await Assert.That(read.Rate).IsEqualTo(1.1234m);
    }

    // 'column_type' changes nothing on SQLite, which keeps the digits of the size.
    [Test]
    [Arguments("postgres", true)]
    [Arguments("sqlite", false)]
    public async Task The_digits_are_those_of_the_column_of_each_database(
        string provider,
        bool takesSix
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var write = async () => await session.AddPriced(1, "a", 1m, 1.123456m);

        if (takesSix)
        {
            await write();

            await Assert.That((await session.PricedOf(1)).Single().Rate).IsEqualTo(1.123456m);
        }
        else
        {
            await Assert.That(write).Throws<ArgumentException>();
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_that_the_column_would_round_is_refused_before_it_is_sent(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () => await session.AddPriced(1, "a", 1.239m, 1m))
            .Throws<ArgumentException>()
            .WithMessageContaining(
                "Priced.price is Decimal(5, 2), which holds 2 digits after the point, and the value has 3"
            );

        await Assert.That(await session.PricedAt(1.239m)).IsEmpty();
    }

    [Test]
    public async Task A_filter_is_not_rounded()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPriced(1, "a", 1.24m, 1m);

        await Assert.That(await session.PricedAt(1.239m)).IsEmpty();
        await Assert.That(await session.PricedAt(1.24m)).Count().IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres", "abcdefghi", "1", "1")]
    [Arguments("sqlite", "abcdefghi", "1", "1")]
    [Arguments("postgres", "a", "1000", "1")]
    [Arguments("sqlite", "a", "1000", "1")]
    [Arguments("postgres", "a", "-1000", "1")]
    [Arguments("sqlite", "a", "-1000", "1")]
    public async Task A_text_that_is_too_long_and_a_number_that_is_too_large_are_refused(
        string provider,
        string name,
        string price,
        string rate
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert
            .That(async () =>
                await session.AddPriced(
                    1,
                    name,
                    decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture),
                    decimal.Parse(rate, System.Globalization.CultureInfo.InvariantCulture)
                )
            )
            .Throws<Exception>();
    }

    // What SQL computes is rounded by PostgreSQL, and what is too large is refused by both.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_computed_number_that_is_too_large_is_refused(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPriced(1, "a", 500m, 1m);

        await Assert.That(async () => await session.MultiplyPrice(1, 2m)).Throws<Exception>();
        await Assert.That((await session.PricedOf(1)).Single().Price).IsEqualTo(500m);
    }

    [Test]
    public async Task What_sql_computes_is_rounded_by_postgresql()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddPriced(1, "a", 1.25m, 1m);
        await session.MultiplyPrice(1, 0.5m);

        await Assert.That((await session.PricedOf(1)).Single().Price).IsEqualTo(0.63m);
    }

    [Test]
    public async Task A_decimal_in_a_text_is_read_back_and_compared_and_ordered_as_a_text()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddForced(1, 9m, 1, 1);
        await session.AddForced(2, 10m, 1, 1);

        await Assert.That((await session.ForcedOf(2)).Single().Amount).IsEqualTo(10m);

        await Assert
            .That((await session.ForcedByAmount()).Select(x => x.Id))
            .IsEquivalentTo([2, 1], CollectionOrdering.Matching);

        await Assert
            .That((await session.ForcedBelow(9m)).Select(x => x.Id))
            .IsEquivalentTo([2]);
    }

    [Test]
    public async Task An_int_in_a_smallint_is_kept_within_its_range_and_refused_beyond_it()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddForced(1, 1m, 32767, 1);

        await Assert.That((await session.ForcedOf(1)).Single().Count).IsEqualTo(32767);

        await Assert.That(async () => await session.AddForced(2, 1m, 32768, 1)).Throws<Exception>();
    }

    [Test]
    public async Task A_type_of_the_user_under_an_int_keeps_its_own_rule()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddForced(1, 1m, 1, 5);

        await Assert.That((await session.ForcedOf(1)).Single().Quantity).IsEqualTo(5);

        await Assert.That(async () => await session.AddForced(2, 1m, 1, -1)).Throws<Exception>();
    }
}
