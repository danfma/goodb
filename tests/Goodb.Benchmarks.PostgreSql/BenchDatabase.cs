using Goodb.Abstractions.Sessions;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Benchmarks.PostgreSql.Schema.Bench;
using Goodb.Provider.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Goodb.Benchmarks.PostgreSql;

/// <summary>
/// The seeded database every library reads and writes. Goodb's generated DDL owns the tables; the peers bind to
/// them. Each benchmark process recreates the schema, so no run starts from rows another one left behind.
/// </summary>
public sealed class BenchDatabase : IAsyncDisposable
{
    /// <summary>The environment variable holding the server's connection string.</summary>
    public const string ConnectionVariable = "GOODB_BENCH_POSTGRES";

    /// <summary>A category with one hundred products, and with twenty posts of ten comments each.</summary>
    public const string ReadCategory = "cat0";

    private const int CategoryCount = 10;
    private const int ProductsPerCategory = 100;
    private const int PostsPerCategory = 20;
    private const int CommentsPerPost = 10;

    private readonly ISessionFactory _sessions;
    private readonly DbContextOptions<BenchDbContext> _contextOptions;

    private BenchDatabase(string connectionString, Guid productId)
    {
        ProductId = productId;
        Connections = NpgsqlDataSource.Create(connectionString);
        _sessions = GoodbPostgres.CreateSessionFactory(connectionString);
        _contextOptions = new DbContextOptionsBuilder<BenchDbContext>()
            .UseNpgsql(Connections)
            .Options;
    }

    /// <summary>The key of a seeded product.</summary>
    public Guid ProductId { get; }

    /// <summary>The pool Dapper, EF Core and plain Npgsql take their connections from.</summary>
    public NpgsqlDataSource Connections { get; }

    public static async Task<BenchDatabase> CreateAsync()
    {
        var connectionString =
            Environment.GetEnvironmentVariable(ConnectionVariable)
            ?? throw new InvalidOperationException(
                $"Set {ConnectionVariable} to a PostgreSQL connection string, or run the project's entry "
                    + "point, which starts a container."
            );

        var database = new BenchDatabase(connectionString, Guid.NewGuid());

        await using (
            var drop = database.Connections.CreateCommand("DROP SCHEMA IF EXISTS bench CASCADE")
        )
        {
            await drop.ExecuteNonQueryAsync();
        }

        await GoodbPostgres.EnsureCreatedAsync(connectionString);
        await database.SeedAsync();

        return database;
    }

    public ValueTask<ISession> OpenSessionAsync() => _sessions.OpenSessionAsync();

    public BenchDbContext NewContext() => new(_contextOptions);

    public async ValueTask DisposeAsync()
    {
        await _sessions.DisposeAsync();
        await Connections.DisposeAsync();
    }

    private async Task SeedAsync()
    {
        await using (var session = await OpenSessionAsync())
        await using (var seeding = await session.BeginTransactionAsync())
        {
            for (var category = 0; category < CategoryCount; category++)
            {
                await SeedCategoryAsync(session, $"cat{category}", isFirst: category == 0);
            }

            await seeding.CommitAsync();
        }

        // Without the index a filtered read would mostly measure the server's table scan.
        await using var prepare = Connections.CreateCommand(
            """
            CREATE INDEX ON bench.product (category);
            CREATE INDEX ON bench.post (category);
            CREATE INDEX ON bench.comment (post_id);
            ANALYZE;
            """
        );
        await prepare.ExecuteNonQueryAsync();
    }

    private async Task SeedCategoryAsync(ISession session, string category, bool isFirst)
    {
        for (var i = 0; i < ProductsPerCategory; i++)
        {
            var id = isFirst && i == 0 ? ProductId : Guid.NewGuid();
            await session.CreateProduct(id, $"product-{i}", category, 9.99m + i, i);
        }

        for (var i = 0; i < PostsPerCategory; i++)
        {
            var post = Guid.NewGuid();
            await session.CreatePost(post, $"post-{i}", category);

            for (var j = 0; j < CommentsPerPost; j++)
            {
                await session.CreateComment(Guid.NewGuid(), $"comment-{i}-{j}", j, post);
            }
        }
    }
}
