using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Updates one column of one product by primary key, with a single statement in every library.</summary>
public class UpdateByKey : OperationBenchmark
{
    private int _quantity;

    [Benchmark(Baseline = true)]
    public async Task<int> Goodb()
    {
        await using var session = await Database.OpenSessionAsync();
        return await session.UpdateProductQuantity(Database.ProductId, ++_quantity);
    }

    [Benchmark]
    public async Task<int> Dapper()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();
        return await connection.ExecuteAsync(
            "UPDATE bench.product SET quantity = @quantity WHERE id = @id",
            new { id = Database.ProductId, quantity = ++_quantity }
        );
    }

    [Benchmark]
    public async Task<int> EfCore()
    {
        var (id, quantity) = (Database.ProductId, ++_quantity);
        await using var context = Database.NewContext();
        return await context
            .Products.Where(x => x.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Quantity, quantity));
    }
}
