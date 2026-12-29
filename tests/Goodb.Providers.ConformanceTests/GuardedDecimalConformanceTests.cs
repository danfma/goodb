using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.GuardedDecimals;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>079: what a column would round is refused on every way that a value of C# takes to it.</summary>
public sealed class GuardedDecimalConformanceTests
{
    private const decimal Over = 1.239m;

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_branch_and_a_fallback_are_refused_whether_they_are_taken_or_not(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness, 1m);

        await RefusedAsync(() => session.ChoosePrice(1, true, Over, 1m).AsTask());
        await RefusedAsync(() => session.ChoosePrice(1, true, 1m, Over).AsTask());
        await RefusedAsync(() => session.PriceOr(1, null, Over).AsTask());
        await RefusedAsync(() => session.PriceOr(1, 1m, Over).AsTask());
        await RefusedAsync(() => session.PriceNested(1, true, null, Over).AsTask());
        await RefusedAsync(() => session.PriceNested(1, false, Over, 1m).AsTask());

        await Assert.That(await session.Prices()).IsEmpty();

        await session.PriceNested(1, true, null, 1.23m);

        await Assert.That((await session.Prices()).Single().Amount).IsEqualTo(1.23m);
        await RefusedAsync(() => session.FillPrice(1, Over).AsTask());
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_value_of_the_session_is_refused_where_it_is_assigned(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var fitting = await OpenAsync(harness, 1.5m);
        await fitting.PriceByDefault(1);
        await using var session = await OpenAsync(harness, Over);

        await RefusedAsync(() => session.PriceFromSession(2).AsTask(), "Price.amount");
        await RefusedAsync(() => session.PriceOfSession(1).AsTask(), "Price.amount");
        await RefusedAsync(() => session.PriceByDefault(2).AsTask(), "Price.fee");
        await RefusedAsync(() => session.PriceTwiceByDefault(2, 3, 1m).AsTask(), "Price.fee");

        await RefusedAsync(
            async () => await session.AddPricesInOrder([new(2, 1m), new(3, 1m)]),
            "Price.fee"
        );

        await Assert.That((await session.Prices()).Select(x => x.Id)).IsEquivalentTo([1]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_is_refused_before_it_is_sent_and_forbids_the_commit(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness, 1m);
        await session.PriceOr(1, 1m, 1m);
        await session.AddSource(1, Over);

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await RefusedAsync(() => session.CopyPrice(1, 1).AsTask());

            await Assert
                .That(async () => await transaction.CommitAsync())
                .Throws<InvalidOperationException>();
        }

        await Assert.That((await session.SourceOf(1)).Single().Taken).IsFalse();
        await Assert.That((await session.Prices()).Single().Amount).IsEqualTo(1m);

        // Without a transaction the statement that ran stays, and the one that would round is not sent.
        await RefusedAsync(() => session.CopyPrice(1, 1).AsTask());

        await Assert.That((await session.SourceOf(1)).Single().Taken).IsTrue();
        await Assert.That((await session.Prices()).Single().Amount).IsEqualTo(1m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_list_of_records_is_refused_as_a_whole(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await OpenAsync(harness, 1m);

        await RefusedAsync(() => session.AddPrices([new(1, 1m), new(2, Over)], 1m).AsTask());
        await RefusedAsync(() => session.AddPrices([new(1, 1m), new(2, 2m)], Over).AsTask());

        await RefusedAsync(async () => await session.AddPricesInOrder([new(1, 1m), new(2, Over)]));

        await Assert.That(await session.Prices()).IsEmpty();
    }

    private static Task<ISession> OpenAsync(ProviderHarness harness, decimal fee) =>
        harness
            .Factory.OpenSessionAsync(new GuardedDecimalsSessionValues { GuardedFee = fee })
            .AsTask();

    private static async Task RefusedAsync(Func<Task> write, string member = "Price.amount") =>
        await Assert
            .That(write)
            .Throws<ArgumentException>()
            .WithMessageContaining(
                $"{member} is Decimal(5, 2), which holds 2 digits after the point, and the value has 3"
            );
}
