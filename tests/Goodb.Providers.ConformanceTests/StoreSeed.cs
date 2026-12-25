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

    /// <summary>
    /// Accounts 1 and 3 are in zone 'n', account 2 in zone 's'. Account 1 has tickets 1 to 3, account 2 tickets 4
    /// and 5, account 3 none.
    /// </summary>
    public static async Task SeedAccountsAsync(ISession session)
    {
        await session.AddZone(1, "n", 5m);
        await session.AddZone(2, "s", 50m);
        await session.AddAccount(1, 1);
        await session.AddAccount(2, 2);
        await session.AddAccount(3, 1);
        await session.AddTicket(1, 1, 3m, 1);
        await session.AddTicket(2, 1, 10m, 2);
        await session.AddTicket(3, 1, 20m, 7);
        await session.AddTicket(4, 2, 60m, 3);
        await session.AddTicket(5, 2, 100m, 60);
    }
}
