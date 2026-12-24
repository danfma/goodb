using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Reads the one hundred products of a category.</summary>
public class ReadManyRows : OperationBenchmark
{
    private const string Sql =
        "SELECT id, name, category, price, quantity FROM bench.product WHERE category = $1";

    [Benchmark(Baseline = true)]
    public async Task<List<Product>> Goodb()
    {
        await using var session = await Database.OpenSessionAsync();
        var products = new List<Product>();

        await foreach (var product in session.ProductsByCategory(BenchDatabase.ReadCategory))
        {
            products.Add(product);
        }

        return products;
    }

    /// <summary>Shows what watching each row for a failure costs inside a transaction.</summary>
    [Benchmark]
    public async Task<List<Product>> GoodbInTransaction()
    {
        await using var session = await Database.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var products = new List<Product>();

        await foreach (var product in session.ProductsByCategory(BenchDatabase.ReadCategory))
        {
            products.Add(product);
        }

        await transaction.CommitAsync();

        return products;
    }

    [Benchmark]
    public async Task<List<ProductRow>> Dapper()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();
        var products = await connection.QueryAsync<ProductRow>(
            "SELECT id, name, category, price, quantity FROM bench.product WHERE category = @category",
            new { category = BenchDatabase.ReadCategory }
        );

        return products.AsList();
    }

    [Benchmark]
    public async Task<List<ProductRow>> EfCore()
    {
        await using var context = Database.NewContext();
        return await context
            .Products.AsNoTracking()
            .Where(x => x.Category == BenchDatabase.ReadCategory)
            .ToListAsync();
    }

    [Benchmark]
    public async Task<List<ProductRow>> Npgsql()
    {
        await using var command = Database.Connections.CreateCommand(Sql);
        command.Parameters.Add(new() { Value = BenchDatabase.ReadCategory });
        await using var reader = await command.ExecuteReaderAsync();
        var products = new List<ProductRow>();

        while (await reader.ReadAsync())
        {
            products.Add(Materialize(reader));
        }

        return products;
    }

    internal static ProductRow Materialize(NpgsqlDataReader reader) =>
        new()
        {
            Id = reader.GetGuid(0),
            Name = reader.GetString(1),
            Category = reader.GetString(2),
            Price = reader.GetDecimal(3),
            Quantity = reader.GetInt32(4),
        };
}
