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
public class ReadDeep : ReadOperation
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

    private const string JoinSql = """
        SELECT p.id AS PostId, p.title AS Title, a.name AS AuthorName, t.id AS TagId, t.label AS Label,
               c.id AS CommentId, c.body AS Body, c.score AS Score, ca.name AS CommentAuthorName
        FROM bench.post p
        JOIN bench.author a ON a.id = p.author_id
        LEFT JOIN bench.tag t ON t.post_id = p.id
        LEFT JOIN bench.comment c ON c.post_id = p.id
        LEFT JOIN bench.author ca ON ca.id = c.author_id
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

    /// <summary>
    /// One flat join intercepted by Dapper.AOT: one round trip that answers every tag beside every comment, so the
    /// repeated tags and comments are dropped by their ids in C#.
    /// </summary>
    [Benchmark]
    public async Task<List<DeepPostView>> DapperAot()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        var rows = await connection.QueryAsync<FlatDeepRow>(JoinSql, new { category = Category });

        var posts = new Dictionary<Guid, DeepPostView>();
        var seen = new HashSet<Guid>();

        foreach (var row in rows)
        {
            if (!posts.TryGetValue(row.PostId, out var post))
            {
                post = new DeepPostView(row.Title, new NameView(row.AuthorName), [], []);
                posts.Add(row.PostId, post);
            }

            if (row.TagId is { } tagId && seen.Add(tagId))
            {
                post.Tags.Add(new TagView(row.Label!));
            }

            if (row.CommentId is { } commentId && seen.Add(commentId))
            {
                post.Comments.Add(
                    new SignedCommentView(
                        row.Body!,
                        row.Score!.Value,
                        new NameView(row.CommentAuthorName!)
                    )
                );
            }
        }

        return [.. posts.Values];
    }

    /// <summary>Three intercepted Dapper.AOT queries, one per level, avoiding the Cartesian product.</summary>
    [Benchmark]
    public async Task<List<DeepPostView>> DapperAotPerLevel()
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

    /// <summary>
    /// A stateless session with one HQL projection of the needed columns per level, grouped in C#. The three are
    /// futures, which a stateless session sends together: one round trip, and no multiplied rows.
    /// </summary>
    [Benchmark]
    public async Task<List<DeepPostView>> NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();

        var postRows = session
            .CreateQuery(
                "select p.Id, p.Title, a.Name from PostRow p join p.Author a where p.Category = :category"
            )
            .SetString("category", Category)
            .Future<object[]>();

        var tagRows = session
            .CreateQuery(
                "select p.Id, t.Label from PostRow p join p.Tags t where p.Category = :category"
            )
            .SetString("category", Category)
            .Future<object[]>();

        var commentRows = session
            .CreateQuery(
                "select p.Id, c.Body, c.Score, a.Name from PostRow p join p.Comments c join c.Author a where p.Category = :category"
            )
            .SetString("category", Category)
            .Future<object[]>();

        var posts = new Dictionary<Guid, DeepPostView>();

        foreach (var row in await postRows.GetEnumerableAsync())
        {
            var post = new DeepPostView((string)row[1], new NameView((string)row[2]), [], []);
            posts.Add((Guid)row[0], post);
        }

        foreach (var row in await tagRows.GetEnumerableAsync())
        {
            posts[(Guid)row[0]].Tags.Add(new TagView((string)row[1]));
        }

        foreach (var row in await commentRows.GetEnumerableAsync())
        {
            var author = new NameView((string)row[3]);

            posts[(Guid)row[0]]
                .Comments.Add(new SignedCommentView((string)row[1], (int)row[2], author));
        }

        return [.. posts.Values];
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
