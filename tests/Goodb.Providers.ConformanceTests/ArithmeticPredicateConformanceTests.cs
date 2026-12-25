using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Warehouse;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Arithmetic in <c>where</c> computes as C# does (025 FR-003 to FR-005).</summary>
public sealed class ArithmeticPredicateConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Integers_divide_and_group_as_in_csharp(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAsync(session, id: 1, stock: 11);
        await AddAsync(session, id: 2, stock: -11);

        await Assert.That(await Ids(session.BinsWithWholeQuotient(11 / 4, 11 % 4))).IsEqualTo("1");

        await Assert
            .That(await Ids(session.BinsWithWholeQuotient(-11 / 4, -11 % 4)))
            .IsEqualTo("2");

        await Assert
            .That(await Ids(session.BinsByPrecedence(11 + (2 * 3) - (10 / 3))))
            .IsEqualTo("1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Narrow_operands_compute_as_int(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAsync(session, id: 1, stock: 1, small: 30_000, tiny: 200);

        await Assert.That(await Ids(session.BinsBeyondNarrow(899_999_999))).IsEqualTo("1");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_real_operand_keeps_the_fraction(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await AddAsync(session, id: 1, stock: 11);

        await Assert.That(await Ids(session.BinsByReal(2.75))).IsEqualTo("1");
        await Assert.That(await Ids(session.BinsByReal(27.5))).IsEqualTo("1");
    }

    private static async Task AddAsync(
        ISession session,
        int id,
        int stock,
        short small = 0,
        byte tiny = 0
    ) =>
        await session.AddBin(
            id,
            name: "bin",
            stock,
            reserved: 0,
            small,
            tiny,
            big: 0,
            ratio: 2.5,
            weight: 1.5f,
            price: 1m
        );

    private static async Task<string> Ids(IAsyncEnumerable<Bin> bins) =>
        string.Join(",", (await bins.ToListAsync()).Select(x => x.Id));
}
