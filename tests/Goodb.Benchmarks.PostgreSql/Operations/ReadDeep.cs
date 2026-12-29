using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;
using NHibernate;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>
/// Twenty posts, each with its author, its three tags, and its ten comments with their authors: three levels, with
/// two collections beside each other, so one join would answer thirty rows per post.
/// </summary>
public class ReadDeep : OperationBenchmark
{
    private const string Category = "p20";

    private const string PostsSql = """
        SELECT p.id AS Id, p.title AS Title, a.name AS AuthorName
        FROM bench.post p
        JOIN bench.author a ON a.id = p.author_id
        WHERE p.category = @category
        """;

    private const string TagsSql = """
        SELECT t.post_id AS PostId, t.label AS Label
        FROM bench.tag t
        JOIN bench.post p ON p.id = t.post_id
        WHERE p.category = @category
        """;

    private const string CommentsSql = """
        SELECT c.post_id AS PostId, c.body AS Body, c.score AS Score, a.name AS AuthorName
        FROM bench.comment c
        JOIN bench.post p ON p.id = c.post_id
        JOIN bench.author a ON a.id = c.author_id
        WHERE p.category = @category
        """;

    private static readonly Func<BenchDbContext, string, IAsyncEnumerable<DeepPostView>> Compiled =
        EF.CompileAsyncQuery(
            (BenchDbContext context, string category) =>
                context
                    .Posts.AsNoTracking()
                    .AsSplitQuery()
                    .Where(x => x.Category == category)
                    .Select(x => new DeepPostView(
                        x.Title,
                        new NameView(x.Author!.Name),
                        x.Tags.Select(t => new TagView(t.Label)).ToList(),
                        x.Comments.Select(c => new SignedCommentView(
                                c.Body,
                                c.Score,
                                new NameView(c.Author!.Name)
                            ))
                            .ToList()
                    ))
        );

    public override string Shape =>
        "title author{name} tags{label}* comments{body score author{name}}*";

    [Benchmark(Baseline = true)]
    public async Task<object> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.PostsDeep(Category);
    }

    /// <summary>Three intercepted Dapper.AOT queries, one per level, avoiding the Cartesian product.</summary>
    [Benchmark]
    public async Task<List<DeepPostView>> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        var postRows = await connection.QueryAsync<PostAuthorRow>(
            PostsSql,
            new { category = Category }
        );

        var tagRows = await connection.QueryAsync<PostTagRow>(TagsSql, new { category = Category });

        var commentRows = await connection.QueryAsync<SignedPostCommentRow>(
            CommentsSql,
            new { category = Category }
        );

        var posts = new Dictionary<Guid, DeepPostView>();

        foreach (var row in postRows)
        {
            posts.Add(row.Id, new DeepPostView(row.Title, new NameView(row.AuthorName), [], []));
        }

        foreach (var tag in tagRows)
        {
            posts[tag.PostId].Tags.Add(new TagView(tag.Label));
        }

        foreach (var comment in commentRows)
        {
            posts[comment.PostId]
                .Comments.Add(
                    new SignedCommentView(
                        comment.Body,
                        comment.Score,
                        new NameView(comment.AuthorName)
                    )
                );
        }

        return [.. posts.Values];
    }

    /// <summary>One command with both collections joined, which is what EF Core does unless told otherwise.</summary>
    [Benchmark]
    public async Task<List<DeepPostView>> EfCore()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await Deep(context.Posts.AsNoTracking()).ToListAsync();
    }

    [Benchmark]
    public async Task<List<DeepPostView>> EfCoreSplit()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        return await Deep(context.Posts.AsNoTracking().AsSplitQuery()).ToListAsync();
    }

    [Benchmark]
    public async Task<List<DeepPostView>> EfCoreCompiled()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();
        var posts = new List<DeepPostView>();

        await foreach (var post in Compiled(context, Category))
        {
            posts.Add(post);
        }

        return posts;
    }

    /// <summary>Three queries sent together (futures), one per collection, so that no rows are multiplied.</summary>
    [Benchmark]
    public async Task<List<PostRow>> NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();
        session.DefaultReadOnly = true;
        session.FlushMode = FlushMode.Manual;

        var posts = session
            .CreateQuery("from PostRow p left join fetch p.Author where p.Category = :category")
            .SetString("category", Category)
            .Future<PostRow>();

        session
            .CreateQuery("from PostRow p left join fetch p.Tags where p.Category = :category")
            .SetString("category", Category)
            .Future<PostRow>();

        session
            .CreateQuery(
                "from PostRow p left join fetch p.Comments c left join fetch c.Author where p.Category = :category"
            )
            .SetString("category", Category)
            .Future<PostRow>();

        return [.. await posts.GetEnumerableAsync()];
    }

    private static IQueryable<DeepPostView> Deep(IQueryable<PostRow> posts) =>
        posts
            .Where(x => x.Category == Category)
            .Select(x => new DeepPostView(
                x.Title,
                new NameView(x.Author!.Name),
                x.Tags.Select(t => new TagView(t.Label)).ToList(),
                x.Comments.Select(c => new SignedCommentView(
                        c.Body,
                        c.Score,
                        new NameView(c.Author!.Name)
                    ))
                    .ToList()
            ));
}
