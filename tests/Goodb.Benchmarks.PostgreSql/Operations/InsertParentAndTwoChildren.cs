using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>Inserts a post and two comments, all or none.</summary>
public class InsertParentAndTwoChildren : OperationBenchmark
{
    [Benchmark(Baseline = true)]
    public async Task<Guid> Goodb()
    {
        await using var session = await Database.OpenSessionAsync();

        return await session.CreatePostWithComments(
            Guid.NewGuid(),
            "title",
            Guid.NewGuid(),
            Guid.NewGuid(),
            "body"
        );
    }

    [Benchmark]
    public async Task Dapper()
    {
        var postId = Guid.NewGuid();
        await using var connection = await Database.Connections.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();

        await connection.ExecuteAsync(
            "INSERT INTO bench.post (id, title, category) VALUES (@id, @title, 'written')",
            new { id = postId, title = "title" },
            transaction
        );

        for (var score = 1; score <= 2; score++)
        {
            await connection.ExecuteAsync(
                "INSERT INTO bench.comment (id, body, score, post_id) VALUES (@id, @body, @score, @postId)",
                new
                {
                    id = Guid.NewGuid(),
                    body = "body",
                    score,
                    postId,
                },
                transaction
            );
        }

        await transaction.CommitAsync();
    }

    [Benchmark]
    public async Task EfCore()
    {
        await using var context = Database.NewContext();

        context.Posts.Add(
            new PostRow
            {
                Id = Guid.NewGuid(),
                Title = "title",
                Category = "written",
                Comments =
                [
                    new CommentRow
                    {
                        Id = Guid.NewGuid(),
                        Body = "body",
                        Score = 1,
                    },
                    new CommentRow
                    {
                        Id = Guid.NewGuid(),
                        Body = "body",
                        Score = 2,
                    },
                ],
            }
        );

        await context.SaveChangesAsync();
    }
}
