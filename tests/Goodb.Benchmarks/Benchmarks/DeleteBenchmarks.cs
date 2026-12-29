using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using Dapper;
using Goodb.Benchmarks.Reporting;
using Goodb.Benchmarks.Schema.Bench;
using Goodb.Benchmarks.Verification;
using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>
/// Delete one row by key, for each library (Goodb = baseline). Each call takes the next row of a pool seeded before
/// the measurement, and a call that deletes nothing fails the benchmark. For full runs the count of calls per
/// iteration is fixed so that the pool is large enough; dry runs keep a small pool and single invocation.
/// </summary>
[Config(typeof(DeleteInvocationConfig))]
public class DeleteBenchmarks : WriteBenchmarkBase, IBoundedPoolOperation
{
    private const string DeleteSql = "DELETE FROM \"bench.product\" WHERE id = @id";
    private const string Hql = "delete from Product where Id = :id";
    private const int InvocationCount = 2048;
    private const int PoolSize = InvocationCount * 80;

    private int _next;
    private int? _poolOverride;

    protected override string Written => "SELECT * FROM \"bench.product\"";

    private int Pool =>
        _poolOverride ?? (IsVerifying ? 3 : BenchmarkPool.ConfiguredSize() ?? PoolSize);

    public void LimitPool(int count) => _poolOverride = count;

    public override async Task SetUpAsync()
    {
        await base.SetUpAsync();
        await Harness.SeedPoolAsync(Pool);
    }

    public override async Task RewindAsync()
    {
        await base.RewindAsync();
        _next = 0;
        await Harness.ExecuteAsync("DELETE FROM \"bench.product\" WHERE category = 'pool'");
        await Harness.SeedPoolAsync(Pool);
    }

    [Benchmark(Baseline = true)]
    public async Task Goodb()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();
        Deleted(await session.DeleteProduct(NextKey()));
    }

    [Benchmark]
    public async Task DapperAot()
    {
        await using var connection = await Harness.OpenConnectionAsync();
        Deleted(await connection.ExecuteAsync(DeleteSql, new { id = NextKey() }));
    }

    [Benchmark]
    public async Task EfCore()
    {
        var id = NextKey();
        await using var context = await Harness.Contexts.CreateDbContextAsync();
        Deleted(await context.Products.Where(p => p.Id == id).ExecuteDeleteAsync());
    }

    [Benchmark]
    public async Task NHibernate()
    {
        using var session = Harness.Nhibernate.OpenSession();
        Deleted(await session.CreateQuery(Hql).SetGuid("id", NextKey()).ExecuteUpdateAsync());
    }

    [Benchmark]
    public async Task NHibernateStateless()
    {
        using var session = Harness.Nhibernate.OpenStatelessSession();
        Deleted(await session.CreateQuery(Hql).SetGuid("id", NextKey()).ExecuteUpdateAsync());
    }

    private Guid NextKey()
    {
        if (_next >= Pool)
        {
            throw new InvalidOperationException("The pool of rows to delete ran out.");
        }

        return SqliteBenchHarness.PoolKey(_next++);
    }

    private static void Deleted(int rows)
    {
        if (rows != 1)
        {
            throw new InvalidOperationException("The pool of rows to delete ran out.");
        }
    }

    private sealed class DeleteInvocationConfig : ManualConfig
    {
        public DeleteInvocationConfig()
        {
            if (!BenchmarkPool.IsDryMode())
            {
                AddJob(Job.Default.WithInvocationCount(InvocationCount).AsMutator());
            }
        }
    }
}
