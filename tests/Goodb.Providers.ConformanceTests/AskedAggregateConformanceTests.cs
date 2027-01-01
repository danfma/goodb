using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.ValueCasts;
using Goodb.UserTypes.Domain;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>An aggregate with <c>as</c> after it is not made the narrower type of its own first (#337).</summary>
public sealed class AskedAggregateConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_the_own_type_does_not_hold_is_given_in_the_asked_one(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Add(session, 1, int.MaxValue, long.MaxValue, 0.1f);
        await Add(session, 2, int.MaxValue, long.MaxValue, 0.2f);

        const long Ints = 2L * int.MaxValue;
        const decimal Longs = 2m * long.MaxValue;

        var grouped = (await session.AskedAggregates()).Single();
        var paged = (await session.AskedAggregatesOfAPage()).Single();

        await Assert.That((grouped.Lines, grouped.Keys)).IsEqualTo((2L, 1L));
        await Assert.That((grouped.Wholes, grouped.Bigs)).IsEqualTo((Ints, Longs));
        await Assert.That(grouped.Singles).IsEqualTo((double)0.1f + 0.2f);
        await Assert.That(grouped.Mean).IsEqualTo(((double)0.1f + 0.2f) / 2);
        await Assert.That((paged.Lines, paged.Wholes, paged.Bigs)).IsEqualTo((2L, Ints, Longs));
        await Assert
            .That((paged.AllLines, paged.AllWholes, paged.AllBigs))
            .IsEqualTo((2L, Ints, Longs));
        await Assert.That((paged.NoWholes, paged.NoBigs)).IsEqualTo((0L, 0m));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_average_divides_once(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Add(session, 1, 2, 2, 2f);
        await Add(session, 2, 4, 4, 4f);

        var divided = (await session.DividedAverages()).Single();

        await Assert
            .That((divided.Asked, divided.Grouped, divided.Plain))
            .IsEqualTo((2.0, 2.0, 2.0));
    }

    // One 1 and nine 0: the product of the average is not the average of the product, which is 0.3.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_product_takes_the_average_that_was_divided(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Add(session, 1, 1, 1, 1f);

        for (var id = 2; id <= 10; id++)
        {
            await Add(session, id, 0, 0, 0f);
        }

        var product = (await session.MultipliedAverages()).Single();
        const double Expected = 0.30000000000000004;

        await Assert
            .That((product.Asked, product.Grouped, product.Plain, product.Before))
            .IsEqualTo((Expected, Expected, Expected, Expected));
    }

    private static async Task Add(ISession session, int id, int whole, long big, float single) =>
        await session.AddCastNumber(
            id,
            1,
            1,
            whole,
            big,
            single,
            null,
            Guid.Empty,
            1m,
            Email.From("ada@example.com")
        );
}
