using Goodb.Abstractions.Sessions;
using Goodb.Providers.ConformanceTests.Schema.Store;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The rows the tests of feature 026 read. Ada has orders 1 to 3, Bob order 4, Cyd none; order 5 is Ada's and has
/// no code.
/// </summary>
internal static class StoreSeed
{
    public static async Task SeedAsync(ISession session)
    {
        await session.AddCustomer(1, "ada", 100.50m);
        await session.AddCustomer(2, "bob", 10m);
        await session.AddCustomer(3, "cyd", 0m);
        await session.RankCustomer(1, 1);
        await session.RankCustomer(3, 3);
        await session.AddOrder(1, 1, 10.10m, 1, new DateOnly(2026, 1, 1), "A");
        await session.AddOrder(2, 1, 20.20m, 2, new DateOnly(2026, 2, 1), "B");
        await session.AddOrder(3, 1, 0.30m, 3, new DateOnly(2026, 3, 1), "A");
        await session.AddOrder(4, 2, 100m, 4, new DateOnly(2026, 1, 15), "Z");
        await session.AddUncodedOrder(5, 1, 0.10m, 5, new DateOnly(2026, 4, 1));
        await session.AddProduct(1, "A", 2.5m);
        await session.AddProduct(2, "B", 7m);
    }
}
