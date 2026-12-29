using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Inserts one product, or updates it when its key is already there (returning the affected row count).</summary>
public class Upsert : OperationBenchmark
{
    private const string Sql = """
        INSERT INTO bench.product (id, name, category, price, quantity)
        VALUES (@id, @name, @category, @price, @quantity)
        ON CONFLICT (id) DO UPDATE SET name = @name, price = @price, quantity = @quantity
        """;

    private static readonly string NHibernateSql = Sql.Replace('@', ':');

    private static readonly Guid Id = BenchDatabase.Key("product-0-42");

    public override string Written => "SELECT * FROM bench.product";

    public override async Task RewindAsync()
    {
        await base.RewindAsync();

        await Database.ExecuteAsync(
            $"UPDATE bench.product SET name = 'before', price = 1.00, quantity = 1 WHERE id = '{Id}'"
        );
    }

    [Benchmark(Baseline = true)]
    public async Task<int> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.UpsertProduct(Id, "upserted", "cat0", 51.99m, 7);
    }

    [Benchmark]
    public async Task<int> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        return await connection.ExecuteAsync(
            Sql,
            new
            {
                id = Id,
                name = "upserted",
                category = "cat0",
                price = 51.99m,
                quantity = 7,
            }
        );
    }

    /// <summary>EF Core has no upsert: its documentation sends this to <c>ExecuteSqlAsync</c>.</summary>
    [Benchmark]
    public async Task<int> EfCore()
    {
        var (id, name, category, price, quantity) = (Id, "upserted", "cat0", 51.99m, 7);
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO bench.product (id, name, category, price, quantity)
            VALUES ({id}, {name}, {category}, {price}, {quantity})
            ON CONFLICT (id) DO UPDATE SET name = {name}, price = {price}, quantity = {quantity}
            """
        );
    }

    /// <summary>NHibernate has no upsert either: a native query.</summary>
    [Benchmark]
    public async Task<int> NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();

        return await Bind(session.CreateSQLQuery(NHibernateSql)).ExecuteUpdateAsync();
    }

    [Benchmark]
    public async Task<int> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        return await Bind(session.CreateSQLQuery(NHibernateSql)).ExecuteUpdateAsync();
    }

    private static IQuery Bind(ISQLQuery query) =>
        query
            .SetGuid("id", Id)
            .SetString("name", "upserted")
            .SetString("category", "cat0")
            .SetDecimal("price", 51.99m)
            .SetInt32("quantity", 7);
}
