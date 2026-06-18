using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.Infrastructure;
using Goodb.Benchmarks.Schema.Bench;
using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>
/// OP-4: set one row's quantity by key, for each library (Goodb = baseline). Each library owns a distinct
/// pre-seeded scratch row (<see cref="SqliteBenchHarness.UpdateKeys"/>), so updates are idempotent and never
/// collide. EF uses the set-based <c>ExecuteUpdate</c> so every library issues a single UPDATE statement.
/// </summary>
public class UpdateBenchmarks : BenchmarkBase
{
    private const string Sql = "UPDATE bench_product SET quantity = @quantity WHERE id = @id";
    private const int NewQuantity = 42;

    [Benchmark(Baseline = true)]
    public async Task Goodb()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();
        await session.UpdateProductQuantity(Harness.UpdateKeys[(int)OrmKind.Goodb], NewQuantity);
        await session.CommitAsync();
    }

    [Benchmark]
    public async Task Dapper()
    {
        await using var connection = await Harness.OpenConnectionAsync();
        await using var trx = await connection.BeginTransactionAsync();

        await SqlMapper.ExecuteAsync(
            connection,
            Sql,
            new { quantity = NewQuantity, id = Harness.UpdateKeys[(int)OrmKind.Dapper] },
            transaction: trx
        );

        await trx.CommitAsync();
    }

    [Benchmark]
    public async Task EfCore()
    {
        var id = Harness.UpdateKeys[(int)OrmKind.EfCore];

        await using var context = Harness.NewEfContext();

        await context
            .Products.Where(p => p.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.Quantity, NewQuantity));

        await context.SaveChangesAsync();
    }
}
