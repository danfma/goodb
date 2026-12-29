using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.Peers;
using Goodb.Benchmarks.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;
using GoodbProduct = Goodb.Benchmarks.Schema.Bench.Product;
using NHibernateQuery = NHibernate.Linq.LinqExtensionMethods;
using PocoProduct = Goodb.Benchmarks.Peers.Product;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>Fetch and materialize all products in a category, for each library (Goodb = baseline).</summary>
public class FilteredReadBenchmarks : ReadBenchmarkBase
{
    private const string Sql =
        "SELECT id, name, category, price, quantity FROM \"bench.product\" WHERE category = @category";

    private static readonly Func<BenchDbContext, string, IAsyncEnumerable<PocoProduct>> Compiled =
        EF.CompileAsyncQuery(
            (BenchDbContext context, string category) =>
                context.Products.AsNoTracking().Where(p => p.Category == category)
        );

    public override string Shape => "id name category price quantity";

    [Benchmark(Baseline = true)]
    public async Task<IReadOnlyList<GoodbProduct>> Goodb()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();

        return await session.ProductsByCategory(Harness.ReadCategory);
    }

    [Benchmark]
    public async Task<List<GoodbProduct>> GoodbStream()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();
        var list = new List<GoodbProduct>();

        await foreach (var product in session.StreamProductsByCategory(Harness.ReadCategory))
        {
            list.Add(product);
        }

        return list;
    }

    [Benchmark]
    public async Task<List<PocoProduct>> DapperAot()
    {
        await using var connection = await Harness.OpenConnectionAsync();

        var rows = await connection.QueryAsync<PocoProduct>(
            Sql,
            new { category = Harness.ReadCategory }
        );

        return rows.AsList();
    }

    [Benchmark]
    public async Task<List<PocoProduct>> EfCore()
    {
        var category = Harness.ReadCategory;
        await using var context = await Harness.Contexts.CreateDbContextAsync();

        return await context
            .Products.AsNoTracking()
            .Where(p => p.Category == category)
            .ToListAsync();
    }

    [Benchmark]
    public async Task<List<PocoProduct>> EfCoreCompiled()
    {
        await using var context = await Harness.Contexts.CreateDbContextAsync();
        var list = new List<PocoProduct>();

        await foreach (var product in Compiled(context, Harness.ReadCategory))
        {
            list.Add(product);
        }

        return list;
    }

    [Benchmark]
    public async Task<List<PocoProduct>> NHibernate()
    {
        var category = Harness.ReadCategory;
        using var session = Harness.Nhibernate.OpenSession();
        session.DefaultReadOnly = true;
        session.FlushMode = FlushMode.Manual;

        return await NHibernateQuery.ToListAsync(
            session.Query<PocoProduct>().Where(p => p.Category == category)
        );
    }

    [Benchmark]
    public async Task<List<PocoProduct>> NHibernateStateless()
    {
        var category = Harness.ReadCategory;
        using var session = Harness.Nhibernate.OpenStatelessSession();

        return await NHibernateQuery.ToListAsync(
            session.Query<PocoProduct>().Where(p => p.Category == category)
        );
    }
}
