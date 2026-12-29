using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;
using NHibernateQuery = NHibernate.Linq.LinqExtensionMethods;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Reads two columns of the one hundred wide rows of a category.</summary>
public class ReadProjected : OperationBenchmark
{
    private const string Sql = "SELECT title, views FROM bench.document WHERE category = @category";

    private static readonly Func<BenchDbContext, string, IAsyncEnumerable<DocumentLine>> Compiled =
        EF.CompileAsyncQuery(
            (BenchDbContext context, string category) =>
                context
                    .Documents.AsNoTracking()
                    .Where(x => x.Category == category)
                    .Select(x => new DocumentLine(x.Title, x.Views))
        );

    public override string Shape => "title views";

    [Benchmark(Baseline = true)]
    public async Task<object> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.DocumentTitles(BenchDatabase.ReadCategory);
    }

    [Benchmark]
    public async Task<List<DocumentLine>> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        var lines = await connection.QueryAsync<DocumentLine>(
            Sql,
            new { category = BenchDatabase.ReadCategory }
        );

        return lines.AsList();
    }

    [Benchmark]
    public async Task<List<DocumentLine>> EfCore()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await context
            .Documents.AsNoTracking()
            .Where(x => x.Category == BenchDatabase.ReadCategory)
            .Select(x => new DocumentLine(x.Title, x.Views))
            .ToListAsync();
    }

    [Benchmark]
    public async Task<List<DocumentLine>> EfCoreCompiled()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();
        var lines = new List<DocumentLine>();

        await foreach (var line in Compiled(context, BenchDatabase.ReadCategory))
        {
            lines.Add(line);
        }

        return lines;
    }

    [Benchmark]
    public async Task<List<DocumentLine>> NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();
        session.FlushMode = FlushMode.Manual;

        return await NHibernateQuery.ToListAsync(
            session
                .Query<DocumentRow>()
                .Where(x => x.Category == BenchDatabase.ReadCategory)
                .Select(x => new DocumentLine(x.Title, x.Views))
        );
    }

    [Benchmark]
    public async Task<List<DocumentLine>> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        return await NHibernateQuery.ToListAsync(
            session
                .Query<DocumentRow>()
                .Where(x => x.Category == BenchDatabase.ReadCategory)
                .Select(x => new DocumentLine(x.Title, x.Views))
        );
    }
}
