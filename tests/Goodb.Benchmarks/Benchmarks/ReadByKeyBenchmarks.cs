using BenchmarkDotNet.Attributes;
using Dapper;
using Microsoft.EntityFrameworkCore;
using GoodbProduct = Goodb.Benchmarks.Schema.Bench.Product;
using PocoProduct = Goodb.Benchmarks.Model.Product;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>OP-1: fetch one product by primary key, materialized, for each library (Goodb = baseline).</summary>
public class ReadByKeyBenchmarks : BenchmarkBase
{
    private const string Sql =
        "SELECT id, name, category, price, quantity FROM bench_product WHERE id = @id";

    [Benchmark(Baseline = true)]
    public async Task<GoodbProduct?> Goodb()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();
        return await session.GetAsync<GoodbProduct>(Harness.ReadKey);
    }

    [Benchmark]
    public async Task<PocoProduct?> Dapper()
    {
        await using var connection = await Harness.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        var result = await connection.QueryFirstOrDefaultAsync<PocoProduct>(
            Sql,
            new { id = Harness.ReadKey },
            transaction
        );

        await transaction.CommitAsync();
        return result;
    }

    [Benchmark]
    public async Task<PocoProduct?> EfCore()
    {
        var id = Harness.ReadKey;
        await using var context = Harness.NewEfContext();
        return await context.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
    }
}
