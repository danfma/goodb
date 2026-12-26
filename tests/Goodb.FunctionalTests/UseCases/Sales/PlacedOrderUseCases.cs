using Goodb.FunctionalTests.Domain.Sales;
using Goodb.FunctionalTests.Infra;
using Goodb.FunctionalTests.Sales;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.FunctionalTests.UseCases.Sales;

/// <summary>046: one query fills an order of a domain that has no reference to Goodb, with its children.</summary>
public sealed class PlacedOrderUseCases
{
    [Test]
    public async Task An_order_is_read_into_the_types_of_the_domain()
    {
        var buyerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var lineId = Guid.NewGuid();

        await using (var write = await PostgresFixture.OpenSessionAsync())
        {
            await write.RegisterCustomer(buyerId, "Ada");
            await write.PlacePurchase(orderId, buyerId);
            await write.AddPurchaseLine(lineId, orderId, "bolt", 10, 0.25m);
            await write.AddPurchaseLine(Guid.NewGuid(), orderId, "nut", 4, 0.50m);
            await write.PayPurchase(Guid.NewGuid(), orderId, 2, 1.00m);
            await write.PayPurchase(Guid.NewGuid(), orderId, 1, 2.00m);
        }

        await using var read = await PostgresFixture.OpenSessionAsync();
        var orders = new List<PlacedOrder>();

        await foreach (var row in read.PlacedOrder(orderId))
        {
            orders.Add(row);
        }

        var order = orders.Single();

        await Assert.That(order.Buyer).IsEqualTo(new Buyer(buyerId, "Ada"));
        await Assert.That(order.Total).IsEqualTo(4.50m);
        await Assert.That(order.Outstanding).IsEqualTo(1.50m);
        await Assert.That(order.Payments.Select(x => x.Sequence).SequenceEqual([1, 2])).IsTrue();
        await Assert.That(order.Lines.Contains(new OrderLine(lineId, "other", 0, 0m))).IsTrue();
    }
}
