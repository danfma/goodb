using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Inserts one hundred products, all or none.</summary>
public class InsertManyRows : WriteOperation
{
    private const int Count = 100;

    // One statement for all rows, the fastest form that Dapper.AOT has short of COPY. Dapper.AOT reads the arrays as
    // list parameters, and caches no command that has one.
    private const string Sql = """
        INSERT INTO bench.product (id, name, category, price, quantity)
        SELECT * FROM unnest(@ids, @names, @categories, @prices, @quantities)
        """;

    protected override string Written => "SELECT * FROM bench.product";

    public override async Task RewindAsync()
    {
        await base.RewindAsync();
        await Database.ExecuteAsync("DELETE FROM bench.product WHERE category = 'written'");
    }

    /// <summary>One statement using Goodb's <c>insert … from row in list</c>.</summary>
    [Benchmark(Baseline = true)]
    public async Task<int> Goodb()
    {
        var products = Records();
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.CreateProducts(products);
    }

    [Benchmark]
    public async Task<int> DapperAot()
    {
        var columns = Columns();
        await using var connection = await Database.Connections.OpenConnectionAsync();

        return await connection.ExecuteAsync(
            Sql,
            new
            {
                ids = columns.Ids,
                names = columns.Names,
                categories = columns.Categories,
                prices = columns.Prices,
                quantities = columns.Quantities,
            }
        );
    }

    [Benchmark]
    public async Task<int> EfCore()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();
        context.Products.AddRange(Rows());

        return await context.SaveChangesAsync();
    }

    [Benchmark]
    public async Task NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();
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
        using var session = Database.Nhibernate.OpenStatelessSession();
        session.SetBatchSize(Count);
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

    private List<ProductRow> Rows()
    {
        var rows = new List<ProductRow>(Count);

        for (var i = 0; i < Count; i++)
        {
            rows.Add(
                new ProductRow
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

    private (
        Guid[] Ids,
        string[] Names,
        string[] Categories,
        decimal[] Prices,
        int[] Quantities
    ) Columns()
    {
        var columns = (
            Ids: new Guid[Count],
            Names: new string[Count],
            Categories: new string[Count],
            Prices: new decimal[Count],
            Quantities: new int[Count]
        );

        for (var i = 0; i < Count; i++)
        {
            columns.Ids[i] = NewId();
            columns.Names[i] = "many";
            columns.Categories[i] = "written";
            columns.Prices[i] = 1.23m;
            columns.Quantities[i] = i;
        }

        return columns;
    }
}
