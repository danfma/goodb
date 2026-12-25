using Goodb.Providers.ConformanceTests.Schema.Store;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary><c>join</c> and <c>left join</c> (026), on every provider.</summary>
public sealed class JoinConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_join_keeps_the_rows_with_a_match(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.PricedByCode(1m).ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        FormattableString.Invariant($"{x.Id} {x.Price:0.##} {x.Cost:0.##}")
                    )
                )
            )
            .IsEqualTo("1 2.5 2.5|3 2.5 7.5|2 7 14");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_left_join_keeps_every_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.WithPrice().ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        FormattableString.Invariant(
                            $"{x.Id} {x.Product} {x.Price:0.##} {x.OrZero:0.##}"
                        )
                    )
                )
            )
            .IsEqualTo("1 1 2.5 2.5|2 2 7 7|3 1 2.5 2.5|4   0|5   0");

        var unpriced = await session.Unpriced().ToListAsync();

        await Assert.That(string.Join(",", unpriced.Select(x => x.Id))).IsEqualTo("4,5");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Joins_a_value_and_a_page_work_together(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await StoreSeed.SeedAsync(session);

        var rows = await session.SpentOnPriced(2).ToListAsync();

        await Assert
            .That(
                string.Join(
                    "|",
                    rows.Select(x =>
                        FormattableString.Invariant(
                            $"{x.Name} {x.OrderId} {x.Price:0.##} {string.Join(",", x.Same)}"
                        )
                    )
                )
            )
            .IsEqualTo("ada 2 7 2|ada 1 2.5 1,3");
    }
}
