using Goodb.Providers.ConformanceTests.Schema.Depot;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Upsert, paging and navigation use the names that <c>db("…")</c> and <c>annotation column</c> give, on both
/// databases.
/// </summary>
public sealed class DatabaseNameConformanceTests
{
    [Test]
    [Arguments("postgres", "depot_people.tb_depositors", "depot_data.tb_crates")]
    [Arguments("sqlite", "tb_depositors", "tb_crates")]
    public async Task Upsert_page_and_navigation_use_the_names_of_the_database(
        string provider,
        string depositors,
        string crates
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddDepositor(1, "Ana");
        await session.AddDepositor(2, "Bruno");

        var inserted = await session.StoreCrate(1, 2, "nails", 5);
        var updated = await session.StoreCrate(2, 2, "nails", 3);

        var page = (await session.DepositorPage(1, 1).ToListAsync()).Single();
        var held = (await session.CratesHeldBy("Bruno").ToListAsync()).Single();

        await Assert.That(inserted).IsEqualTo(5);
        await Assert.That(updated).IsEqualTo(8);
        await Assert.That(page.Name).IsEqualTo("Bruno");
        await Assert.That(page.Crates.Single().Stock).IsEqualTo(8);
        await Assert.That($"{held.Code} of {held.Holder}").IsEqualTo("nails of Bruno");

        await Assert
            .That(
                await harness.RowsAsync(
                    $"SELECT d.name FROM {crates} c JOIN {depositors} d ON d.id = c.holder_ref "
                        + "WHERE c.qty_on_hand = 8"
                )
            )
            .IsEquivalentTo(["Bruno"]);
    }
}
