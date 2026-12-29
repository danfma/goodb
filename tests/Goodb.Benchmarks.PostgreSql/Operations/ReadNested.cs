using BenchmarkDotNet.Attributes;
using Dapper;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Microsoft.EntityFrameworkCore;

namespace Goodb.Benchmarks.PostgreSql.Operations;

/// <summary>
/// Reads twenty posts with their ten comments each. Every library does it in one round trip: Goodb aggregates
/// the comments into arrays, EF Core and Dapper join and group the repeated rows on the client.
/// </summary>
public class ReadNested : OperationBenchmark
{
    private const string Sql = """
        SELECT p.id, p.title, c.body, c.score
        FROM bench.post p LEFT JOIN bench.comment c ON c.post_id = p.id
        WHERE p.category = @category
        ORDER BY p.id
        """;

    [Benchmark(Baseline = true)]
    public async Task<int> Goodb()
    {
        await using var session = await Database.OpenSessionAsync();
        var posts = await session.PostsWithComments(BenchDatabase.ReadCategory);
        var comments = 0;

        foreach (var post in posts)
        {
            comments += post.Comments.Count;
        }

        return comments;
    }

    [Benchmark]
    public async Task<int> Dapper()
    {
        await using var connection = await Database.Connections.OpenConnectionAsync();
        var posts = new Dictionary<Guid, PostView>();

        await connection.QueryAsync<Guid, string, CommentView, PostView>(
            Sql,
            (id, title, comment) =>
            {
                if (!posts.TryGetValue(id, out var post))
                {
                    post = new PostView(title, []);
                    posts.Add(id, post);
                }

                post.Comments.Add(comment);

                return post;
            },
            new { category = BenchDatabase.ReadCategory },
            splitOn: "title,body"
        );

        return posts.Values.Sum(x => x.Comments.Count);
    }

    [Benchmark]
    public async Task<int> EfCore()
    {
        await using var context = Database.NewContext();

        var posts = await context
            .Posts.AsNoTracking()
            .Where(x => x.Category == BenchDatabase.ReadCategory)
            .Select(x => new PostView(
                x.Title,
                x.Comments.Select(c => new CommentView(c.Body, c.Score)).ToList()
            ))
            .ToListAsync();

        return posts.Sum(x => x.Comments.Count);
    }
}
