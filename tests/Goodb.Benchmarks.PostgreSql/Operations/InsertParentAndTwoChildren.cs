using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Inserts a post and two comments, all or none, using Goodb's batched <c>with</c> block.</summary>
public class InsertParentAndTwoChildren : OperationBenchmark
{
    private const string InsertPostSql =
        "INSERT INTO bench.post (id, title, category, author_id) VALUES (@id, @title, 'written', @author)";

    private const string InsertCommentSql = """
        INSERT INTO bench.comment (id, body, score, created_at, post_id, author_id)
        VALUES (@id, @body, @score, @createdAt, @postId, @author)
        """;

    private const string OneCommandSql = """
        INSERT INTO bench.post (id, title, category, author_id) VALUES (@postId, @title, 'written', @author);
        INSERT INTO bench.comment (id, body, score, created_at, post_id, author_id)
        VALUES (@firstId, @body, 1, @createdAt, @postId, @author);
        INSERT INTO bench.comment (id, body, score, created_at, post_id, author_id)
        VALUES (@secondId, @body, 2, @createdAt, @postId, @author)
        """;

    private static readonly Guid AuthorId = BenchDatabase.Key("author-0");
    private static readonly DateTime CreatedAt = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    public override string Written =>
        """
            SELECT p.id, p.title, p.category, p.author_id, c.id, c.body, c.score, c.created_at, c.post_id, c.author_id
            FROM bench.post p
            JOIN bench.comment c ON c.post_id = p.id
            WHERE p.category = 'written'
            """;

    public override async Task RewindAsync()
    {
        await base.RewindAsync();

        await Database.ExecuteAsync(
            """
            DELETE FROM bench.comment c USING bench.post p WHERE c.post_id = p.id AND p.category = 'written';
            DELETE FROM bench.post WHERE category = 'written';
            """
        );
    }

    [Benchmark(Baseline = true)]
    public async Task<Guid> Goodb()
    {
        await using var session = await Database.Goodb.OpenSessionAsync();

        return await session.CreatePostWithComments(
            NewId(),
            "title",
            NewId(),
            NewId(),
            "body",
            AuthorId,
            CreatedAt
        );
    }

    [Benchmark]
    public async Task DapperAot()
    {
        var postId = NewId();
        await using var connection = await Database.Connections.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await connection.ExecuteAsync(
            InsertPostSql,
            new
            {
                id = postId,
                title = "title",
                author = AuthorId,
            },
            transaction
        );

        for (var score = 1; score <= 2; score++)
        {
            await connection.ExecuteAsync(
                InsertCommentSql,
                new
                {
                    id = NewId(),
                    body = "body",
                    score,
                    createdAt = CreatedAt,
                    postId,
                    author = AuthorId,
                },
                transaction
            );
        }

        await transaction.CommitAsync();
    }

    /// <summary>All three statements in one command: one round trip, and one implicit transaction.</summary>
    [Benchmark]
    public async Task DapperAotOneCommand()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();

        await connection.ExecuteAsync(
            OneCommandSql,
            new
            {
                postId = NewId(),
                title = "title",
                firstId = NewId(),
                secondId = NewId(),
                body = "body",
                createdAt = CreatedAt,
                author = AuthorId,
            }
        );
    }

    [Benchmark]
    public async Task EfCore()
    {
        await using var context = await Database.Contexts.CreateDbContextAsync();

        context.Posts.Add(
            new PostRow
            {
                Id = NewId(),
                Title = "title",
                Category = "written",
                AuthorId = AuthorId,
                Comments =
                [
                    new CommentRow
                    {
                        Id = NewId(),
                        Body = "body",
                        Score = 1,
                        CreatedAt = CreatedAt,
                        AuthorId = AuthorId,
                    },
                    new CommentRow
                    {
                        Id = NewId(),
                        Body = "body",
                        Score = 2,
                        CreatedAt = CreatedAt,
                        AuthorId = AuthorId,
                    },
                ],
            }
        );

        await context.SaveChangesAsync();
    }

    [Benchmark]
    public async Task NHibernate()
    {
        using var session = Database.Nhibernate.OpenSession();
        using var transaction = session.BeginTransaction();

        var author = await session.LoadAsync<AuthorRow>(AuthorId);
        var post = Post(author);
        await session.SaveAsync(post);
        await session.SaveAsync(Comment(post, author, 1));
        await session.SaveAsync(Comment(post, author, 2));

        await transaction.CommitAsync();
    }

    [Benchmark]
    public async Task NHibernateStateless()
    {
        using var session = Database.Nhibernate.OpenStatelessSession();
        using var transaction = session.BeginTransaction();

        var author = new AuthorRow { Id = AuthorId };
        var post = Post(author);
        await session.InsertAsync(post);
        await session.InsertAsync(Comment(post, author, 1));
        await session.InsertAsync(Comment(post, author, 2));

        await transaction.CommitAsync();
    }

    private PostRow Post(AuthorRow author) =>
        new()
        {
            Id = NewId(),
            Title = "title",
            Category = "written",
            Author = author,
        };

    private CommentRow Comment(PostRow post, AuthorRow author, int score) =>
        new()
        {
            Id = NewId(),
            Body = "body",
            Score = score,
            CreatedAt = CreatedAt,
            Post = post,
            Author = author,
        };
}
