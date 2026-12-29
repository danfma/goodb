using Goodb.Abstractions.Querying;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.PostgreSql.Tests.Schema.Catalog;
using Goodb.Testing.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Provider.PostgreSql.Tests;

// US9 (T113): the default snake_case convention is applied end-to-end against real PostgreSQL. A
// multi-word entity (StockItem) and member (itemName) round-trip through the snake_case table/column
// names `stock_item` / `item_name` (FR-055, SC-015).
public sealed class NamingTests
{
    [Test]
    public async Task Snake_case_table_and_column_round_trip()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        var connectionString = database.ConnectionString;

        // Schema/table created by the generated DDL (schema-qualified, snake_case).
        await GoodbPostgres.EnsureCreatedAsync(connectionString);

        await using var factory = GoodbPostgres.CreateSessionFactory(connectionString);
        var id = Guid.NewGuid();

        await using (var session = await factory.OpenSessionAsync())
        {
            await session.CreateStockItem(id, "bolt");
        }

        await using (var session = await factory.OpenSessionAsync())
        {
            var item = await session.GetAsync(new StockItemKey(id));
            await Assert.That(item).IsNotNull();
            await Assert.That(item!.ItemName).IsEqualTo("bolt");
        }
    }
}
