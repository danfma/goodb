using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;
using NHibernate.Transform;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Reads posts and their ten comments each, at 1, 20 and 200 parents.</summary>
public class ReadNested : ReadOperation
{
    private const string JoinSql = """
        SELECT p.id AS PostId, p.title AS Title, c.body AS Body, c.score AS Score
        FROM bench.post p
        LEFT JOIN bench.comment c ON c.post_id = p.id
        WHERE p.category = @category
        """;

    private const string PostsSql = """
        SELECT id AS Id, title AS Title
        FROM bench.post
        WHERE category = @category
        """;

    private const string CommentsSql = """
        SELECT c.post_id AS PostId, c.body AS Body, c.score AS Score
        FROM bench.comment c
        JOIN bench.post p ON p.id = c.post_id
        WHERE p.category = @category
        """;

    private static readonly Func<BenchDbContext, string, IAsyncEnumerable<PostView>> Compiled =
        EF.CompileAsyncQuery(
            (BenchDbContext context, string category) =>
                context
                    .Posts.AsNoTracking()
                    .Where(x => x.Category == category)
                    .Select(x => new PostView(
                        x.Title,
                        x.Comments.Select(c => new CommentView(c.Body, c.Score)).ToList()
                    ))
        );

    [Params(1, 20, 200)]
    public int Parents { get; set; }

    public override string Shape => "title comments{body score}*";

    private string Category => $"p{Parents}";

    [Benchmark(Baseline = true)]
    public async Task<object> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.PostsWithComments(Category);
    }

    /// <summary>One flat join intercepted by Dapper.AOT, grouped in C#.</summary>
    [Benchmark]
    public async Task<List<PostView>> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        var rows = await connection.QueryAsync<FlatPostCommentRow>(
            JoinSql,
            new { category = Category }
        );

        var posts = new Dictionary<Guid, PostView>(Parents);

        foreach (var row in rows)
        {
            if (!posts.TryGetValue(row.PostId, out var post))
            {
                post = new PostView(row.Title, []);
                posts.Add(row.PostId, post);
            }

            if (row.Body is not null)
            {
                post.Comments.Add(new CommentView(row.Body, row.Score));
            }
        }

        return [.. posts.Values];
    }

    /// <summary>Two intercepted Dapper.AOT queries, one per level.</summary>
    [Benchmark]
    public async Task<List<PostView>> DapperAotPerLevel()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        var postRows = await connection.QueryAsync<PostSummaryRow>(
            PostsSql,
            new { category = Category }
        );

        var commentRows = await connection.QueryAsync<PostCommentRow>(
            CommentsSql,
            new { category = Category }
        );

        var posts = new Dictionary<Guid, PostView>(Parents);

        foreach (var row in postRows)
        {
            posts.Add(row.Id, new PostView(row.Title, []));
        }

        foreach (var comment in commentRows)
        {
            posts[comment.PostId].Comments.Add(new CommentView(comment.Body, comment.Score));
        }

        return [.. posts.Values];
    }

    [Benchmark]
    public async Task<List<PostView>> EfCore()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();
        var category = Category;

        return await context
            .Posts.AsNoTracking()
            .Where(x => x.Category == category)
            .Select(x => new PostView(
                x.Title,
                x.Comments.Select(c => new CommentView(c.Body, c.Score)).ToList()
            ))
            .ToListAsync();
    }

    [Benchmark]
    public async Task<List<PostView>> EfCoreSplit()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();
        var category = Category;

        return await context
            .Posts.AsNoTracking()
            .AsSplitQuery()
            .Where(x => x.Category == category)
            .Select(x => new PostView(
                x.Title,
                x.Comments.Select(c => new CommentView(c.Body, c.Score)).ToList()
            ))
            .ToListAsync();
    }

    [Benchmark]
    public async Task<List<PostView>> EfCoreCompiled()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();
        var posts = new List<PostView>();

        await foreach (var post in Compiled(context, Category))
        {
            posts.Add(post);
        }

        return posts;
    }

    [Benchmark]
    public async Task<IList<PostRow>> NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();
        session.DefaultReadOnly = true;
        session.FlushMode = FlushMode.Manual;

        return await session
            .CreateQuery("from PostRow p left join fetch p.Comments where p.Category = :category")
            .SetString("category", Category)
            .SetResultTransformer(Transformers.DistinctRootEntity)
            .ListAsync<PostRow>();
    }

    /// <summary>A stateless session with a projection of the needed columns in one flat join, grouped in C#.</summary>
    [Benchmark]
    public async Task<List<PostView>> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        var rows = await session
            .CreateQuery(
                "select p.Id, p.Title, c.Body, c.Score from PostRow p left join p.Comments c where p.Category = :category"
            )
            .SetString("category", Category)
            .ListAsync<object?[]>();

        var posts = new Dictionary<Guid, PostView>(Parents);

        foreach (var row in rows)
        {
            var id = (Guid)row[0]!;

            if (!posts.TryGetValue(id, out var post))
            {
                post = new PostView((string)row[1]!, []);
                posts.Add(id, post);
            }

            if (row[2] is string body)
            {
                post.Comments.Add(new CommentView(body, (int)row[3]!));
            }
        }

        return [.. posts.Values];
    }
}
