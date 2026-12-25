using Goodb.Providers.ConformanceTests.Schema.Ledger;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Writes whose result depends on the row they change or on a member that is left out. What a single <c>set</c>
/// reads is in <see cref="ArithmeticWriteConformanceTests"/>; here two members trade places.
/// </summary>
public sealed class LedgerWriteConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Swapped_and_compound_assignments_read_the_row_as_it_was(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.OpenAccount(1, 3, 10);

        var swapped = (await session.SwapSides(1))!;
        var added = (await session.AddToSides(1, 100))!;

        await Assert.That(swapped.Debit).IsEqualTo(10);
        await Assert.That(swapped.Credit).IsEqualTo(3);
        await Assert.That(swapped.Memo).IsEqualTo("swapped");
        await Assert.That(added.Debit).IsEqualTo(3);
        await Assert.That(added.Credit).IsEqualTo(113);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_member_of_the_conflict_key_inserts_another_row(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(await session.EnrollAccount(1)).IsEqualTo(1);
        await Assert.That(await session.EnrollAccount(2)).IsEqualTo(2);

        var rows = await session.Accounts().ToListAsync();

        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows.All(x => x.Debit == 0 && x.Code is null)).IsTrue();
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_Decimal_key_of_another_scale_conflicts_and_the_update_swaps_members(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.PriceAccount(1, 1m);
        var stored = await session.PriceAccount(2, 1.00m);

        await Assert.That(stored.Id).IsEqualTo(1);
        await Assert.That(stored.Debit).IsEqualTo(2);
        await Assert.That(stored.Credit).IsEqualTo(1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_missing_value_of_a_binding_takes_the_fallback(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.OpenAccount(1, 0, 0);

        await Assert.That(await session.InheritMemo(2, 1)).IsEqualTo(1);

        var rows = await session.Accounts().ToListAsync();

        await Assert.That(rows[0].Memo).IsEqualTo("none");
        await Assert.That(rows[1].Memo).IsNull();
    }
}
