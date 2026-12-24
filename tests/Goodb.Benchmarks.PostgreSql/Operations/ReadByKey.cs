using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Reads one product by primary key.</summary>
public class ReadByKey : OperationBenchmark
{
    private const string Sql =
        "SELECT id, name, category, price, quantity FROM bench.product WHERE id = $1";

    [Benchmark(Baseline = true)]
    public async Task<Product?> Goodb()
    {
        await using var session = await Database.OpenSessionAsync();
        return await session.GetAsync<Product>(Database.ProductId);
    }

    /// <summary>What an explicit transaction adds to a single read: one round trip to end it.</summary>
    [Benchmark]
    public async Task<Product?> GoodbInTransaction()
    {
        await using var session = await Database.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var product = await session.GetAsync<Product>(Database.ProductId);
        await transaction.CommitAsync();

        return product;
    }

    [Benchmark]
    public async Task<ProductRow?> Dapper()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();
        return await connection.QueryFirstOrDefaultAsync<ProductRow>(
            "SELECT id, name, category, price, quantity FROM bench.product WHERE id = @id",
            new { id = Database.ProductId }
        );
    }

    [Benchmark]
    public async Task<ProductRow?> EfCore()
    {
        var id = Database.ProductId;
        await using var context = Database.NewContext();
        return await context.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
    }

    [Benchmark]
    public async Task<ProductRow?> Npgsql()
    {
        await using var command = Database.Connections.CreateCommand(Sql);
        command.Parameters.Add(new() { Value = Database.ProductId });
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? ReadManyRows.Materialize(reader) : null;
    }
}
