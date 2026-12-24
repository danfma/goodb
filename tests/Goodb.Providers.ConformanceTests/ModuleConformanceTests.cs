using Goodb.Providers.ConformanceTests.Schema.Crm;
using Goodb.Providers.ConformanceTests.Schema.Sales;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Two modules declare entities of the same name; each unit reads and writes its own module's.</summary>
public sealed class ModuleConformanceTests
{
    private static readonly Guid CrmCustomer = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid CrmOrder = Guid.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");

    [Test]
    public async Task Each_module_keeps_its_own_rows_relationships_and_bindings()
    {
        var (postgres, sqlite) = await BothProviders.Observe(async harness =>
        {
            await using var session = await harness.Factory.OpenSessionAsync();

            await session.AddSalesCustomer(1, "sales customer");
            await session.AddSalesOrder(2, "sales buyer", 10);
            await session.AddCrmCustomer(Guid.Empty, "crm customer", 1);
            await session.AddCrmOrder(CrmCustomer, "crm buyer", CrmOrder);
            await session.DeleteSalesCustomer(1);

            var sales = await session.SalesCustomers().ToListAsync();
            var crm = await session.CrmCustomers().ToListAsync();
            var salesOrder = (await session.SalesOrdersOf("sales buyer").ToListAsync()).Single();
            var crmOrder = (await session.CrmOrdersOf("crm buyer").ToListAsync()).Single();
            var salesOrders = (await session.SalesCustomerOrders(2).ToListAsync()).Single();
            var crmOrders = (await session.CrmCustomerOrders(CrmCustomer).ToListAsync()).Single();

            return (IReadOnlyList<string>)
                [
                    "sales: " + string.Join(", ", sales.Select(x => $"{x.Id} {x.Name}")),
                    "crm: " + string.Join(", ", crm.Select(x => $"{x.Name} {x.Tier}")),
                    $"sales order: {salesOrder.Id} {salesOrder.Customer.Name}",
                    $"crm order: {crmOrder.OrderId} {crmOrder.Customer} {crmOrder.Tier}",
                    $"sales collection: {salesOrders.Name} {salesOrders.Orders.Single().Id}",
                    $"crm collection: {crmOrders.Name} {crmOrders.Orders.Single().Id}",
                ];
        });

        await Assert
            .That(postgres)
            .IsEquivalentTo([
                "sales: 2 sales buyer",
                "crm: crm buyer 2, crm customer 1",
                "sales order: 10 sales buyer",
                $"crm order: {CrmOrder} crm buyer 2",
                "sales collection: sales buyer 10",
                $"crm collection: crm buyer {CrmOrder}",
            ]);

        await Assert.That(sqlite).IsEquivalentTo(postgres);
    }
}
