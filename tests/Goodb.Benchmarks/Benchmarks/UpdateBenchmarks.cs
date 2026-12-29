using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.Schema.Bench;
using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>Update one row's quantity by key, for each library (Goodb = baseline).</summary>
public class UpdateBenchmarks : WriteBenchmarkBase
{
    private const string Sql = "UPDATE \"bench.product\" SET quantity = @quantity WHERE id = @id";
    private const string Hql = "update Product set Quantity = :quantity where Id = :id";
    private const int NewQuantity = 42;

    protected override string Written => "SELECT * FROM \"bench.product\"";

    public override async Task RewindAsync()
    {
        await base.RewindAsync();

        await Harness.ExecuteAsync(
            "UPDATE \"bench.product\" SET quantity = 1 WHERE category = 'scratch'"
        );
    }

    [Benchmark(Baseline = true)]
    public async Task Goodb()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();
        await session.UpdateProductQuantity(Harness.UpdateKey, NewQuantity);
    }

    [Benchmark]
    public async Task DapperAot()
    {
        await using var connection = await Harness.OpenConnectionAsync();

        await connection.ExecuteAsync(Sql, new { quantity = NewQuantity, id = Harness.UpdateKey });
    }

    [Benchmark]
    public async Task EfCore()
    {
        var id = Harness.UpdateKey;
        await using var context = await Harness.Contexts.CreateDbContextAsync();

        await context
            .Products.Where(p => p.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.Quantity, NewQuantity));
    }

    [Benchmark]
    public async Task NHibernate()
    {
        using var session = Harness.Nhibernate.OpenSession();

        await session
            .CreateQuery(Hql)
            .SetInt32("quantity", NewQuantity)
            .SetGuid("id", Harness.UpdateKey)
            .ExecuteUpdateAsync();
    }

    [Benchmark]
    public async Task NHibernateStateless()
    {
        using var session = Harness.Nhibernate.OpenStatelessSession();

        await session
            .CreateQuery(Hql)
            .SetInt32("quantity", NewQuantity)
            .SetGuid("id", Harness.UpdateKey)
            .ExecuteUpdateAsync();
    }
}
