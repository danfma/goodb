using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;
using NHibernateQuery = NHibernate.Linq.LinqExtensionMethods;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Reads the one hundred products of a category.</summary>
public class ReadManyRows : OperationBenchmark
{
    private const string Sql =
        "SELECT id, name, category, price, quantity FROM bench.product WHERE category = @category";

    private static readonly Func<BenchDbContext, string, IAsyncEnumerable<ProductRow>> Compiled =
        EF.CompileAsyncQuery(
            (BenchDbContext context, string category) =>
                context.Products.AsNoTracking().Where(x => x.Category == category)
        );

    public override string Shape => "id name category price quantity";

    [Benchmark(Baseline = true)]
    public async Task<IReadOnlyList<Product>> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.ProductsByCategory(BenchDatabase.ReadCategory);
    }

    /// <summary>Streaming form via <c>stream query</c>.</summary>
    [Benchmark]
    public async Task<List<Product>> GoodbStream()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();
        var products = new List<Product>();

        await foreach (var product in session.StreamProductsByCategory(BenchDatabase.ReadCategory))
        {
            products.Add(product);
        }

        return products;
    }

    /// <summary>Shows what running the read inside an explicit transaction costs.</summary>
    [Benchmark]
    public async Task<IReadOnlyList<Product>> GoodbInTransaction()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var products = await session.ProductsByCategory(BenchDatabase.ReadCategory);
        await transaction.CommitAsync();

        return products;
    }

    [Benchmark]
    public async Task<List<ProductRow>> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        var products = await connection.QueryAsync<ProductRow>(
            Sql,
            new { category = BenchDatabase.ReadCategory }
        );

        return products.AsList();
    }

    [Benchmark]
    public async Task<List<ProductRow>> EfCore()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await context
            .Products.AsNoTracking()
            .Where(x => x.Category == BenchDatabase.ReadCategory)
            .ToListAsync();
    }

    [Benchmark]
    public async Task<List<ProductRow>> EfCoreCompiled()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();
        var products = new List<ProductRow>();

        await foreach (var product in Compiled(context, BenchDatabase.ReadCategory))
        {
            products.Add(product);
        }

        return products;
    }

    [Benchmark]
    public async Task<List<ProductRow>> NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();
        session.DefaultReadOnly = true;
        session.FlushMode = FlushMode.Manual;

        return await NHibernateQuery.ToListAsync(
            session.Query<ProductRow>().Where(x => x.Category == BenchDatabase.ReadCategory)
        );
    }

    [Benchmark]
    public async Task<List<ProductRow>> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        return await NHibernateQuery.ToListAsync(
            session.Query<ProductRow>().Where(x => x.Category == BenchDatabase.ReadCategory)
        );
    }
}
