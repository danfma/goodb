using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Reads one product by primary key.</summary>
public class ReadByKey : ReadOperation
{
    private const string Sql =
        "SELECT id, name, category, price, quantity FROM bench.product WHERE id = @id";

    private static readonly Func<BenchDbContext, Guid, Task<ProductRow?>> Compiled =
        EF.CompileAsyncQuery(
            (BenchDbContext context, Guid id) =>
                context.Products.AsNoTracking().FirstOrDefault(x => x.Id == id)
        );

    private static readonly Guid Id = BenchDatabase.Key("product-0-42");

    public override string Shape => "id name category price quantity";

    [Benchmark(Baseline = true)]
    public async Task<Product?> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.GetAsync(new ProductKey(Id));
    }

    /// <summary>What an explicit transaction adds to a single read: one round trip to end it.</summary>
    [Benchmark]
    public async Task<Product?> GoodbInTransaction()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();
        await using var transaction = await session.BeginTransactionAsync();
        var product = await session.GetAsync(new ProductKey(Id));
        await transaction.CommitAsync();

        return product;
    }

    [Benchmark]
    public async Task<ProductRow?> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        return await connection.QueryFirstOrDefaultAsync<ProductRow>(Sql, new { id = Id });
    }

    [Benchmark]
    public async Task<ProductRow?> EfCore()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await context.Products.AsNoTracking().FirstOrDefaultAsync(x => x.Id == Id);
    }

    [Benchmark]
    public async Task<ProductRow?> EfCoreCompiled()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await Compiled(context, Id);
    }

    [Benchmark]
    public async Task<ProductRow?> NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();
        session.DefaultReadOnly = true;
        session.FlushMode = FlushMode.Manual;

        return await session.GetAsync<ProductRow>(Id);
    }

    [Benchmark]
    public async Task<ProductRow?> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        return await session.GetAsync<ProductRow>(Id);
    }
}
