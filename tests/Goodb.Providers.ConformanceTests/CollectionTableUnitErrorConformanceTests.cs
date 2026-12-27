using System.Data.Common;
using Goodb.Providers.ConformanceTests.Schema.FreightNorth;
using Goodb.Providers.ConformanceTests.Schema.Rack;

namespace Goodb.Providers.ConformanceTests;

// Feature 048: what an error of the database in an item leaves of its command, in a transaction of the session and without one.
public sealed class CollectionTableUnitErrorConformanceTests
{
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_transaction_in_which_an_item_failed_is_not_committed(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        await Assert
            .That(async () => await session.NorthAddRoute(1, [new Leg("O", 1)]))
            .ThrowsException();

        // The owner was written when the item failed, so the session commits nothing of the transaction.
        await Assert
            .That(async () => await transaction.CommitAsync())
            .Throws<InvalidOperationException>();
        await transaction.DisposeAsync();
        await using var other = await harness.Factory.OpenSessionAsync();

        await Assert.That((await other.NorthRoutes().ToListAsync()).Count).IsEqualTo(0);
    }

    // The database refuses the item after the owner was written and the items that leave were deleted.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_command_by_itself_whose_item_failed_leaves_nothing(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        var home = new Address("Main", 1, null);
        var tooLong = home with { Street = new string('s', 41) };
        await session.AddFullCustomer(1, [home], new Dictionary<string, Address>());

        await Assert
            .That(async () => await session.SetAddresses(1, [tooLong]))
            .Throws<DbException>();

        await Assert
            .That(async () =>
                await session.AddFullCustomer(2, [tooLong], new Dictionary<string, Address>())
            )
            .Throws<DbException>();

        var kept = (await session.CustomerAddresses(1).ToListAsync()).Single();

        await Assert.That(kept.Addresses.Single().Street).IsEqualTo("Main");
        await Assert.That(kept.Version).IsEqualTo(0);
        await Assert.That(await session.CustomerAddresses(2).ToListAsync()).IsEmpty();
    }
}
