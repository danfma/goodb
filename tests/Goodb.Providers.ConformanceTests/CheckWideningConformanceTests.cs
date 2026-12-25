using Goodb.Providers.ConformanceTests.Schema.Widening;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A check computes in the types C# gives its arithmetic, on both databases.</summary>
public sealed class CheckWideningConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_product_of_two_bytes_is_an_int(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddByteProduct(1, 200, 200);

        await Assert.That(async () => await session.AddByteProduct(2, 0, 200)).ThrowsException();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_product_of_two_shorts_is_an_int(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShortProduct(1, 200, 200);

        await Assert
            .That(async () => await session.AddShortProduct(2, -200, 200))
            .ThrowsException();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_negation_of_a_short_is_an_int(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShortNegation(1, short.MinValue);

        await Assert.That(async () => await session.AddShortNegation(2, 1)).ThrowsException();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_sum_of_two_shorts_is_an_int(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddShortSum(1, 20000);

        await Assert.That(async () => await session.AddShortSum(2, -20000)).ThrowsException();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_product_of_literals_compared_with_a_long_is_a_long(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddLongBound(1, 3_999_999_999);

        await Assert
            .That(async () => await session.AddLongBound(2, 4_000_000_000))
            .ThrowsException();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_long_and_a_fraction_are_added_as_doubles(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddLongFraction(1, 9_007_199_254_740_993);

        await Assert
            .That(async () => await session.AddLongFraction(2, 9_007_199_254_740_995))
            .ThrowsException();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Two_fractions_are_added_as_doubles(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddDoubleSum(1, 0.1 + 0.2);

        await Assert.That(async () => await session.AddDoubleSum(2, 0.3)).ThrowsException();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_computed_whole_number_is_compared_with_a_float_as_a_float(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddFloatNext(1, 16_777_216, 16_777_216f);

        await Assert
            .That(async () => await session.AddFloatNext(2, 16_777_216, 16_777_218f))
            .ThrowsException();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_computed_whole_number_is_compared_with_a_decimal_exactly(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddPriceAbove(1, 0, 1m);

        await Assert
            .That(async () => await session.AddPriceAbove(2, 0, 0.9999999999999999999999m))
            .ThrowsException();
    }
}
