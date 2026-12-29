using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.Schema.Bench;
using PocoProduct = Goodb.Benchmarks.Peers.Product;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>Inserts one hundred products in a transaction, for each library (Goodb = baseline).</summary>
public class InsertManyRowsBenchmarks : WriteBenchmarkBase
{
    private const int Count = 100;

    private const string Sql =
        "INSERT INTO \"bench.product\" (id, name, category, price, quantity) VALUES (@Id, @Name, @Category, @Price, @Quantity)";

    protected override string Written => "SELECT * FROM \"bench.product\"";

    public override async Task RewindAsync()
    {
        await base.RewindAsync();
        await Harness.ExecuteAsync("DELETE FROM \"bench.product\" WHERE category = 'written'");
    }

    [Benchmark(Baseline = true)]
    public async Task<int> Goodb()
    {
        var products = Records();
        await using var session = await Harness.OpenGoodbSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var written = await session.CreateProducts(products);
        await transaction.CommitAsync();

        return written;
    }

    [Benchmark]
    public async Task<int> DapperAot()
    {
        var rows = Rows();
        await using var connection = await Harness.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var written = await connection.ExecuteAsync(Sql, rows, transaction);
        await transaction.CommitAsync();

        return written;
    }

    [Benchmark]
    public async Task<int> EfCore()
    {
        await using var context = await Harness.Contexts.CreateDbContextAsync();
        context.Products.AddRange(Rows());

        return await context.SaveChangesAsync();
    }

    [Benchmark]
    public async Task NHibernate()
    {
        using var session = Harness.Nhibernate.OpenSession();
        using var transaction = session.BeginTransaction();

        foreach (var row in Rows())
        {
            await session.SaveAsync(row);
        }

        await transaction.CommitAsync();
    }

    [Benchmark]
    public async Task NHibernateStateless()
    {
        using var session = Harness.Nhibernate.OpenStatelessSession();
        using var transaction = session.BeginTransaction();

        foreach (var row in Rows())
        {
            await session.InsertAsync(row);
        }

        await transaction.CommitAsync();
    }

    private List<NewProduct> Records()
    {
        var products = new List<NewProduct>(Count);

        for (var i = 0; i < Count; i++)
        {
            products.Add(new NewProduct(NewId(), "many", "written", 1.23m, i));
        }

        return products;
    }

    private List<PocoProduct> Rows()
    {
        var rows = new List<PocoProduct>(Count);

        for (var i = 0; i < Count; i++)
        {
            rows.Add(
                new PocoProduct
                {
                    Id = NewId(),
                    Name = "many",
                    Category = "written",
                    Price = 1.23m,
                    Quantity = i,
                }
            );
        }

        return rows;
    }
}
