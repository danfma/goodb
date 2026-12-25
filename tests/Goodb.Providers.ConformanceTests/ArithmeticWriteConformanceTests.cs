using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Warehouse;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Arithmetic on the right side of <c>set</c> and of an inserted value (025).</summary>
public sealed class ArithmeticWriteConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Set_computes_from_the_stored_values(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAsync(session, id: 1);

        await Assert.That(await session.TakeStock(id: 1, n: 3)).IsEqualTo(1);
        await Assert.That((await BinAsync(session, 1)).Stock).IsEqualTo(7);

        await session.Receive(id: 1, n: 5);
        var bin = await BinAsync(session, 1);

        await Assert.That(bin.Stock).IsEqualTo(12);
        await Assert.That(bin.Reserved).IsEqualTo(7);
        await Assert.That(bin.Big).IsEqualTo(95L);
        await Assert.That(bin.Small).IsEqualTo((short)21);
        await Assert.That(bin.Tiny).IsEqualTo((byte)31);
        await Assert.That(bin.Ratio).IsEqualTo(7.5);
        await Assert.That(bin.Weight).IsEqualTo(1.0f);
        await Assert.That(bin.Price).IsEqualTo(14.99m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Set_reads_the_row_as_it_was_before_the_statement(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAsync(session, id: 1);

        await Assert.That(await session.Shuffle(id: 1, n: 11)).IsEqualTo(0);
        await Assert.That(await session.Shuffle(id: 1, n: 3)).IsEqualTo(1);

        var bin = await BinAsync(session, 1);

        await Assert.That(bin.Stock).IsEqualTo(33);
        await Assert.That(bin.Big).IsEqualTo(-97L);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Insert_computes_from_the_parameters(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.AddComputedBin(id: 9, count: 7, price: 1.25m, small: 9, tiny: 9, weight: 7);
        var bin = await BinAsync(session, 9);

        await Assert.That(bin.Stock).IsEqualTo(15);
        await Assert.That(bin.Big).IsEqualTo(21_000_000_000L);
        await Assert.That(bin.Ratio).IsEqualTo(1.0);
        await Assert.That(bin.Weight).IsEqualTo(7.0f);
        await Assert.That(bin.Price).IsEqualTo(8.75m);
        await Assert.That(bin.Discount).IsEqualTo(-1.25m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_compound_assignment_takes_its_right_side_as_one_value(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAsync(session, id: 1);

        await session.TakeSum(id: 1, a: 5, b: 3);
        var bin = await BinAsync(session, 1);

        await Assert.That(bin.Big).IsEqualTo(92L);
        await Assert.That(bin.Ratio).IsEqualTo(0.5);
        await Assert.That(bin.Price).IsEqualTo(7.99m);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_condition_over_a_missing_value_is_missing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAsync(session, id: 1);
        await session.AddBareBin(id: 2);

        var rows = await session.ReservedConditions().ToListAsync();

        await Assert.That(string.Join(",", rows.Select(x => x.Id))).IsEqualTo("2,1");
        await Assert
            .That($"{rows[0].High} {rows[0].Low} {rows[0].Either} {rows[0].Among}")
            .IsEqualTo("   ");
        await Assert.That(rows[0].Settled).IsFalse();
        await Assert
            .That($"{rows[1].High} {rows[1].Low} {rows[1].Either} {rows[1].Among}")
            .IsEqualTo("False True False False");
    }

    private static async Task AddAsync(ISession session, int id) =>
        await session.AddBin(
            id,
            name: "bin",
            stock: 10,
            reserved: 2,
            small: 20,
            tiny: 30,
            big: 100,
            ratio: 2.5,
            weight: 1.5f,
            price: 9.99m
        );

    private static async Task<Bin> BinAsync(ISession session, int id) =>
        (await session.BinById(id).ToListAsync()).Single();
}
