using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.Schema.Bench;
using PocoProduct = Goodb.Benchmarks.Model.Product;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>
/// OP-3: insert one row with a fresh key per invocation, for each library (Goodb = baseline). No cleanup —
/// the table grows identically for every library, so the relative comparison stays fair. Note Goodb's
/// generated insert also materializes the row via RETURNING (its idiom); the others issue a bare INSERT.
/// </summary>
public class InsertBenchmarks : BenchmarkBase
{
    private const string Sql =
        "INSERT INTO bench_product (id, name, category, price, quantity) VALUES (@id, @name, @category, @price, @quantity)";

    [Benchmark(Baseline = true)]
    public async Task Goodb()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();
        await session.CreateProduct(Guid.NewGuid(), "ins", "ins", 1.23m, 1);
        await session.CommitAsync();
    }

    [Benchmark]
    public async Task Dapper()
    {
        await using var connection = await Harness.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await SqlMapper.ExecuteAsync(
            connection,
            Sql,
            new
            {
                id = Guid.NewGuid(),
                name = "ins",
                category = "ins",
                price = 1.23m,
                quantity = 1,
            },
            transaction
        );

        await transaction.CommitAsync();
    }

    [Benchmark]
    public async Task EfCore()
    {
        await using var context = Harness.NewEfContext();
        context.Products.Add(
            new PocoProduct
            {
                Id = Guid.NewGuid(),
                Name = "ins",
                Category = "ins",
                Price = 1.23m,
                Quantity = 1,
            }
        );
        await context.SaveChangesAsync();
    }
}
