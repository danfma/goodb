using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Twenty posts with their three latest comments, and the count and average score of all their comments.</summary>
public class ReadTopPerParent : OperationBenchmark
{
    private const string Category = "p20";

    // Dapper.AOT and NHibernate run this one statement; NHibernate's parameters are written ":name".
    private const string Sql = """
        SELECT p.id AS PostId, p.title AS Title, s.total AS Total, s.average AS Average, c.body AS Body, c.score AS Score
        FROM bench.post p
        CROSS JOIN LATERAL (
            SELECT CAST(count(*) AS int) AS total, CAST(avg(score) AS float8) AS average
            FROM bench.comment WHERE post_id = p.id) s
        LEFT JOIN LATERAL (
            SELECT body, score, created_at
            FROM bench.comment WHERE post_id = p.id ORDER BY created_at DESC LIMIT 3) c ON true
        WHERE p.category = @category
        ORDER BY p.id, c.created_at DESC
        """;

    private static readonly string NHibernateSql = Sql.Replace("@category", ":category");

    private static readonly Func<BenchDbContext, string, IAsyncEnumerable<TopPostView>> Compiled =
        EF.CompileAsyncQuery(
            (BenchDbContext context, string category) =>
                context
                    .Posts.AsNoTracking()
                    .Where(x => x.Category == category)
                    .Select(x => new TopPostView(
                        x.Title,
                        x.Comments.OrderByDescending(c => c.CreatedAt)
                            .Take(3)
                            .Select(c => new CommentView(c.Body, c.Score))
                            .ToList(),
                        x.Comments.Count(),
                        x.Comments.Average(c => (double?)c.Score)
                    ))
        );

    public override string Shape => "title latest{body score} count average";

    [Benchmark(Baseline = true)]
    public async Task<object> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.PostsWithLatestComments(Category);
    }

    /// <summary>One flat LATERAL query intercepted by Dapper.AOT, grouped in C#.</summary>
    [Benchmark]
    public async Task<List<TopPostView>> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();
        var rows = await connection.QueryAsync<FlatTopCommentRow>(Sql, new { category = Category });
        var posts = new Dictionary<Guid, TopPostView>();

        foreach (var row in rows)
        {
            if (!posts.TryGetValue(row.PostId, out var post))
            {
                post = new TopPostView(row.Title, [], row.Total, row.Average);
                posts.Add(row.PostId, post);
            }

            if (row.Body is not null)
            {
                post.Latest.Add(new CommentView(row.Body, row.Score));
            }
        }

        return [.. posts.Values];
    }

    [Benchmark]
    public async Task<List<TopPostView>> EfCore()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await Top(context.Posts.AsNoTracking()).ToListAsync();
    }

    [Benchmark]
    public async Task<List<TopPostView>> EfCoreSplit()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await Top(context.Posts.AsNoTracking().AsSplitQuery()).ToListAsync();
    }

    [Benchmark]
    public async Task<List<TopPostView>> EfCoreCompiled()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();
        var posts = new List<TopPostView>();

        await foreach (var post in Compiled(context, Category))
        {
            posts.Add(post);
        }

        return posts;
    }

    /// <summary>Neither HQL nor NHibernate's LINQ limits a collection per parent, so this is a native query.</summary>
    [Benchmark]
    public async Task<List<TopPostView>> NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();
        session.FlushMode = FlushMode.Manual;

        return await ReadTopNativeAsync(session.CreateSQLQuery(NHibernateSql));
    }

    [Benchmark]
    public async Task<List<TopPostView>> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        return await ReadTopNativeAsync(session.CreateSQLQuery(NHibernateSql));
    }

    private static async Task<List<TopPostView>> ReadTopNativeAsync(ISQLQuery query)
    {
        var rows = await query
            .AddScalar("PostId", NHibernateUtil.Guid)
            .AddScalar("Title", NHibernateUtil.String)
            .AddScalar("Total", NHibernateUtil.Int32)
            .AddScalar("Average", NHibernateUtil.Double)
            .AddScalar("Body", NHibernateUtil.String)
            .AddScalar("Score", NHibernateUtil.Int32)
            .SetString("category", Category)
            .ListAsync<object[]>();

        var posts = new Dictionary<Guid, TopPostView>();

        foreach (var row in rows)
        {
            var id = (Guid)row[0];

            if (!posts.TryGetValue(id, out var post))
            {
                post = new TopPostView((string)row[1], [], (int)row[2], (double?)row[3]);
                posts.Add(id, post);
            }

            if (row[4] is string body)
            {
                post.Latest.Add(new CommentView(body, (int)row[5]));
            }
        }

        return [.. posts.Values];
    }

    private static IQueryable<TopPostView> Top(IQueryable<PostRow> posts) =>
        posts
            .Where(x => x.Category == Category)
            .Select(x => new TopPostView(
                x.Title,
                x.Comments.OrderByDescending(c => c.CreatedAt)
                    .Take(3)
                    .Select(c => new CommentView(c.Body, c.Score))
                    .ToList(),
                x.Comments.Count(),
                x.Comments.Average(c => (double?)c.Score)
            ));
}
