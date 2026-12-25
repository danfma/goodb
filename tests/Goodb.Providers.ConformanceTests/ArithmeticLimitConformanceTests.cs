using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Warehouse;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Where the databases do not agree: overflow and division by zero (025, "Limits"). These tests record what each
/// one does, so that the documentation cannot drift from it.
/// </summary>
public sealed class ArithmeticLimitConformanceTests
{
    [Test]
    public async Task An_overflow_fails_on_postgres_and_goes_on_in_sqlite()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await AddAsync(session);

            return
            [
                await Outcome(async () => await session.GrowStock(1, int.MaxValue)),
                await Outcome(async () => await session.GrowBig(1, long.MaxValue)),
                await Outcome(async () => await session.GrowSmall(1, short.MaxValue)),
                await Outcome(async () => (await BinAsync(session)).Stock),
            ];
        });

        await Assert.That(string.Join(" ", postgres)).IsEqualTo("fails fails fails 10");

        // SQLite takes all three writes: an Int and a Short beyond their ranges and a Long turned into a real
        // number. Reading the row then fails.
        await Assert.That(string.Join(" ", sqlite)).IsEqualTo("1 1 1 fails");
    }

    [Test]
    public async Task A_division_by_zero_fails_on_postgres_and_is_null_in_sqlite()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();
            await AddAsync(session);

            return
            [
                await Outcome(async () => (await session.BinsDividingStock(0).ToListAsync()).Count),
                await Outcome(async () => (await session.BinsDividingRatio(0).ToListAsync()).Count),
                await Outcome(async () => await session.SplitStock(1, 0)),
                await Outcome(async () =>
                {
                    await session.SplitReserved(1, 0);

                    return $"{(await BinAsync(session)).Reserved?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null"}";
                }),
                await Outcome(async () => await session.DividePrice(1, 0m)),
            ];
        });

        await Assert.That(string.Join(" ", postgres)).IsEqualTo("fails fails fails fails fails");
        await Assert.That(string.Join(" ", sqlite)).IsEqualTo("0 0 fails null fails");
    }

    private static async Task<string> Outcome<T>(Func<Task<T>> run)
    {
        try
        {
            return $"{await run()}";
        }
        catch (Exception exception)
            when (exception
                    is DbException
                        or OverflowException
                        or InvalidOperationException
                        or FormatException
                        or InvalidCastException
            )
        {
            return "fails";
        }
    }

    private static async Task AddAsync(ISession session) =>
        await session.AddBin(
            id: 1,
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

    private static async Task<Bin> BinAsync(ISession session) =>
        (await session.BinById(1).ToListAsync()).Single();
}
