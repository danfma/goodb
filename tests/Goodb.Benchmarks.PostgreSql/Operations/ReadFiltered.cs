using System.Text;
using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;
using NHibernateQuery = NHibernate.Linq.LinqExtensionMethods;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>
/// A list with three optional filters (category, lowest price, part of the name), of which only the category is
/// given, ordered by price, first page of twenty.
/// </summary>
public class ReadFiltered : ReadOperation
{
    private const int PageSize = 20;

    private const string Sql = """
        SELECT id, name, category, price, quantity
        FROM bench.product
        WHERE (CAST(@category AS text) IS NULL OR category = @category)
          AND (CAST(@minPrice AS numeric) IS NULL OR price >= @minPrice)
          AND (CAST(@text AS text) IS NULL OR strpos(name, @text) > 0)
        ORDER BY price, id
        LIMIT @size
        """;

    // The fragments of the text that has only the conditions of the filters that are given.
    private const string SelectSql = """
        SELECT id, name, category, price, quantity
        FROM bench.product
        WHERE TRUE
        """;

    private const string CategorySql = " AND category = @category";

    private const string MinPriceSql = " AND price >= @minPrice";

    private const string TextSql = " AND strpos(name, @text) > 0";

    private const string PageSql = " ORDER BY price, id LIMIT @size";

    // EF Core drops the conditions of the parameters that are null: it keeps one command per combination of nulls.
    private static readonly Func<
        BenchDbContext,
        string?,
        decimal?,
        string?,
        int,
        IAsyncEnumerable<ProductRow>
    > Compiled = EF.CompileAsyncQuery(
        (BenchDbContext context, string? category, decimal? minPrice, string? text, int size) =>
            context
                .Products.AsNoTracking()
                .Where(x => category == null || x.Category == category)
                .Where(x => minPrice == null || x.Price >= minPrice)
                .Where(x => text == null || x.Name.Contains(text))
                .OrderBy(x => x.Price)
                .ThenBy(x => x.Id)
                .Take(size)
    );

    // The filters are values of the running program: which ones are given is not in any query.
    private string? Category { get; set; } = BenchDatabase.ReadCategory;

    private decimal? MinPrice { get; set; }

    private string? Text { get; set; }

    public override string Shape => "[] id name category price quantity";

    // The check also gives the two other filters, each with a value that leaves rows out.
    public override int Variants => 2;

    public override void Use(int variant) =>
        (MinPrice, Text) = variant == 0 ? ((decimal?)null, (string?)null) : (20m, "1");

    [Benchmark(Baseline = true)]
    public async Task<IReadOnlyList<Product>> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.ListProducts(
            PageSize,
            category: Category,
            min_price: MinPrice,
            text: Text
        );
    }

    [Benchmark]
    public async Task<List<ProductRow>> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        var products = await connection.QueryAsync<ProductRow>(
            Sql,
            new
            {
                category = Category,
                minPrice = MinPrice,
                text = Text,
                size = PageSize,
            }
        );

        return products.AsList();
    }

    /// <summary>
    /// The text is put together for each call, with the conditions of the given filters only. Dapper.AOT caches no
    /// command for a text that is not a constant, so this call makes a new command each time.
    /// </summary>
    [Benchmark]
    public async Task<List<ProductRow>> DapperAotComposed()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        var products = await connection.QueryAsync<ProductRow>(
            ComposedSql(),
            new
            {
                category = Category,
                minPrice = MinPrice,
                text = Text,
                size = PageSize,
            }
        );

        return products.AsList();
    }

    [Benchmark]
    public async Task<List<ProductRow>> EfCore()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await Filtered(context.Products.AsNoTracking()).ToListAsync();
    }

    [Benchmark]
    public async Task<List<ProductRow>> EfCoreCompiled()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();
        var products = new List<ProductRow>();

        await foreach (var product in Compiled(context, Category, MinPrice, Text, PageSize))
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

        return await NHibernateQuery.ToListAsync(Filtered(session.Query<ProductRow>()));
    }

    [Benchmark]
    public async Task<List<ProductRow>> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        return await NHibernateQuery.ToListAsync(Filtered(session.Query<ProductRow>()));
    }

    private string ComposedSql()
    {
        var sql = new StringBuilder(SelectSql, capacity: 256);

        if (Category is not null)
        {
            sql.Append(CategorySql);
        }

        if (MinPrice is not null)
        {
            sql.Append(MinPriceSql);
        }

        if (Text is not null)
        {
            sql.Append(TextSql);
        }

        return sql.Append(PageSql).ToString();
    }

    private IQueryable<ProductRow> Filtered(IQueryable<ProductRow> query)
    {
        if (Category is not null)
        {
            var category = Category;
            query = query.Where(x => x.Category == category);
        }

        if (MinPrice is { } minPrice)
        {
            query = query.Where(x => x.Price >= minPrice);
        }

        if (Text is not null)
        {
            var text = Text;
            query = query.Where(x => x.Name.Contains(text));
        }

        return query.OrderBy(x => x.Price).ThenBy(x => x.Id).Take(PageSize);
    }
}
