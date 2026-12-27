using BenchmarkDotNet.Attributes;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>
/// Writes rows with one insert from a list, and with one insert for each, both in a transaction that is rolled back, so
/// that the table is the same for every invocation.
/// </summary>
public class InsertManyRows : OperationBenchmark
{
    private IReadOnlyList<NewProduct> _products = [];

    [Params(1, 100, 10_000)]
    public int Rows { get; set; }

    public override async Task CreateDatabase()
    {
        await base.CreateDatabase();

        _products =
        [
            .. Enumerable
                .Range(0, Rows)
                .Select(x => new NewProduct(Guid.NewGuid(), "many", "written", 9.99m, x)),
        ];
    }

    [Benchmark(Baseline = true)]
    public async Task<int> List()
    {
        await using var session = await Database.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var written = await session.CreateProducts(_products);
        await transaction.RollbackAsync();

        return written;
    }

    [Benchmark]
    public async Task Loop()
    {
        await using var session = await Database.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();

        foreach (var product in _products)
        {
            await session.CreateProduct(
                product.Id,
                product.Name,
                product.Category,
                product.Price,
                product.Quantity
            );
        }

        await transaction.RollbackAsync();
    }
}
