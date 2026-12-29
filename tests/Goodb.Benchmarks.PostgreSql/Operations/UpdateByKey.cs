using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Updates one product's quantity by primary key.</summary>
public class UpdateByKey : OperationBenchmark
{
    private const string Sql = "UPDATE bench.product SET quantity = @quantity WHERE id = @id";

    private static readonly Guid Id = BenchDatabase.Key("product-0-42");

    private int _quantity = 100;

    public override string Written => "SELECT * FROM bench.product";

    public override async Task RewindAsync()
    {
        await base.RewindAsync();
        _quantity = 100;
        await Database.ExecuteAsync($"UPDATE bench.product SET quantity = 42 WHERE id = '{Id}'");
    }

    [Benchmark(Baseline = true)]
    public async Task<int> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.UpdateProductQuantity(Id, ++_quantity);
    }

    [Benchmark]
    public async Task<int> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        return await connection.ExecuteAsync(Sql, new { quantity = ++_quantity, id = Id });
    }

    [Benchmark]
    public async Task<int> EfCore()
    {
        var quantity = ++_quantity;
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await context
            .Products.Where(x => x.Id == Id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Quantity, quantity));
    }

    [Benchmark]
    public async Task<int> NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();

        return await session
            .CreateQuery("update ProductRow set Quantity = :quantity where Id = :id")
            .SetInt32("quantity", ++_quantity)
            .SetGuid("id", Id)
            .ExecuteUpdateAsync();
    }

    [Benchmark]
    public async Task<int> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        return await session
            .CreateQuery("update ProductRow set Quantity = :quantity where Id = :id")
            .SetInt32("quantity", ++_quantity)
            .SetGuid("id", Id)
            .ExecuteUpdateAsync();
    }
}
