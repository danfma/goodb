using System.Globalization;
using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Goodb.Benchmarks.Verification;
using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>
/// Deletes one product by primary key. Each call takes the next row of a pool seeded before the measurement, and a
/// call that deletes nothing fails the benchmark.
/// </summary>
public class DeleteByKey : OperationBenchmark, IBoundedPoolOperation
{
    private const string Sql = "DELETE FROM bench.product WHERE id = @id";
    private const int PoolSize = 300_000;

    /// <summary>Optional pool override propagated to child benchmark processes (for example, dry smokes).</summary>
    public const string PoolVariable = "GOODB_BENCH_DELETE_POOL";

    private Guid[] _keys = [];
    private int _next;
    private int? _poolOverride;

    public override string Written => "SELECT * FROM bench.product";

    private int Pool => _poolOverride ?? ConfiguredPool() ?? (IsVerifying ? 3 : PoolSize);

    /// <summary>Uses a smaller pool when running non-benchmark wire diagnostics.</summary>
    public void LimitPool(int count) => _poolOverride = count;

    public override async Task SetUpAsync()
    {
        await base.SetUpAsync();
        await Database.SeedPoolAsync(Pool);

        // Computed before the measurement, so that no call pays for its key.
        _keys = [.. Enumerable.Range(0, Pool).Select(x => BenchDatabase.Key($"pool-{x}"))];
    }

    public override async Task RewindAsync()
    {
        await base.RewindAsync();
        _next = 0;
        await Database.ExecuteAsync("DELETE FROM bench.product WHERE category = 'pool'");
        await Database.SeedPoolAsync(Pool);
    }

    [Benchmark(Baseline = true)]
    public async Task<int> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return Deleted(await session.DeleteProduct(NextKey()));
    }

    [Benchmark]
    public async Task<int> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        return Deleted(await connection.ExecuteAsync(Sql, new { id = NextKey() }));
    }

    [Benchmark]
    public async Task<int> EfCore()
    {
        var id = NextKey();
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return Deleted(await context.Products.Where(x => x.Id == id).ExecuteDeleteAsync());
    }

    [Benchmark]
    public async Task<int> NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();

        return Deleted(
            await session
                .CreateQuery("delete from ProductRow where Id = :id")
                .SetGuid("id", NextKey())
                .ExecuteUpdateAsync()
        );
    }

    [Benchmark]
    public async Task<int> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        return Deleted(
            await session
                .CreateQuery("delete from ProductRow where Id = :id")
                .SetGuid("id", NextKey())
                .ExecuteUpdateAsync()
        );
    }

    private Guid NextKey()
    {
        if (_next >= _keys.Length)
        {
            throw new InvalidOperationException("The pool of rows to delete ran out.");
        }

        return _keys[_next++];
    }

    private static int? ConfiguredPool() =>
        int.TryParse(
            Environment.GetEnvironmentVariable(PoolVariable),
            CultureInfo.InvariantCulture,
            out var configured
        )
            ? configured
            : null;

    private static int Deleted(int rows) =>
        rows == 1
            ? rows
            : throw new InvalidOperationException("The pool of rows to delete ran out.");
}
