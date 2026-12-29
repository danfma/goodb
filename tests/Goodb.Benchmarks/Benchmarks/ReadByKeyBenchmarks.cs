using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.Peers;
using Goodb.Benchmarks.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;
using GoodbProduct = Goodb.Benchmarks.Schema.Bench.Product;
using PocoProduct = Goodb.Benchmarks.Peers.Product;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>Fetch one product by primary key, materialized, for each library (Goodb = baseline).</summary>
public class ReadByKeyBenchmarks : ReadBenchmarkBase
{
    private const string Sql =
        "SELECT id, name, category, price, quantity FROM \"bench.product\" WHERE id = @id";

    private static readonly Func<BenchDbContext, Guid, Task<PocoProduct?>> Compiled =
        EF.CompileAsyncQuery(
            (BenchDbContext context, Guid id) =>
                context.Products.AsNoTracking().FirstOrDefault(p => p.Id == id)
        );

    public override string Shape => "id name category price quantity";

    [Benchmark(Baseline = true)]
    public async Task<GoodbProduct?> Goodb()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();

        return await session.GetAsync(new ProductKey(Harness.ReadKey));
    }

    [Benchmark]
    public async Task<PocoProduct?> DapperAot()
    {
        await using var connection = await Harness.OpenConnectionAsync();

        return await connection.QueryFirstOrDefaultAsync<PocoProduct>(
            Sql,
            new { id = Harness.ReadKey }
        );
    }

    [Benchmark]
    public async Task<PocoProduct?> EfCore()
    {
        var id = Harness.ReadKey;
        await using var context = await Harness.Contexts.CreateDbContextAsync();

        return await context.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
    }

    [Benchmark]
    public async Task<PocoProduct?> EfCoreCompiled()
    {
        await using var context = await Harness.Contexts.CreateDbContextAsync();

        return await Compiled(context, Harness.ReadKey);
    }

    [Benchmark]
    public async Task<PocoProduct?> NHibernate()
    {
        using var session = Harness.Nhibernate.OpenSession();
        session.DefaultReadOnly = true;
        session.FlushMode = FlushMode.Manual;

        return await session.GetAsync<PocoProduct>(Harness.ReadKey);
    }

    [Benchmark]
    public async Task<PocoProduct?> NHibernateStateless()
    {
        using var session = Harness.Nhibernate.OpenStatelessSession();

        return await session.GetAsync<PocoProduct>(Harness.ReadKey);
    }
}
