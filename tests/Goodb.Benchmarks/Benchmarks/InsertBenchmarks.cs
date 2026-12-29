using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.Schema.Bench;
using PocoProduct = Goodb.Benchmarks.Peers.Product;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>Insert one product row, for each library (Goodb = baseline).</summary>
public class InsertBenchmarks : WriteBenchmarkBase
{
    private const string Sql =
        "INSERT INTO \"bench.product\" (id, name, category, price, quantity) VALUES (@id, @name, @category, @price, @quantity)";

    protected override string Written => "SELECT * FROM \"bench.product\"";

    public override async Task RewindAsync()
    {
        await base.RewindAsync();
        await Harness.ExecuteAsync("DELETE FROM \"bench.product\" WHERE category = 'ins'");
    }

    [Benchmark(Baseline = true)]
    public async Task Goodb()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();
        await session.CreateProduct(NewId(), "ins", "ins", 1.23m, 1);
    }

    [Benchmark]
    public async Task DapperAot()
    {
        await using var connection = await Harness.OpenConnectionAsync();

        await connection.ExecuteAsync(
            Sql,
            new
            {
                id = NewId(),
                name = "ins",
                category = "ins",
                price = 1.23m,
                quantity = 1,
            }
        );
    }

    [Benchmark]
    public async Task EfCore()
    {
        await using var context = await Harness.Contexts.CreateDbContextAsync();
        context.Products.Add(Product());
        await context.SaveChangesAsync();
    }

    [Benchmark]
    public async Task NHibernate()
    {
        using var session = Harness.Nhibernate.OpenSession();
        await session.SaveAsync(Product());
        await session.FlushAsync();
    }

    [Benchmark]
    public async Task NHibernateStateless()
    {
        using var session = Harness.Nhibernate.OpenStatelessSession();
        await session.InsertAsync(Product());
    }

    private PocoProduct Product() =>
        new()
        {
            Id = NewId(),
            Name = "ins",
            Category = "ins",
            Price = 1.23m,
            Quantity = 1,
        };
}
