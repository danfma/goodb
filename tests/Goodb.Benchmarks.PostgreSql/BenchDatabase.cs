using System.Security.Cryptography;
using System.Text;
using Goodb.Abstractions.Sessions;
using Goodb.Benchmarks.Contracts;
using Goodb.Benchmarks.PostgreSql.Peers;
using Goodb.Provider.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace Goodb.Benchmarks.PostgreSql;

/// <summary>
/// The seeded database every library reads and writes. Goodb's generated DDL owns the tables; the peers bind to
/// them. Each benchmark process recreates the schema, so no run starts from rows another one left behind. The rows
/// are written by set-based SQL with keys that follow from their positions, so every process has the same ones.
/// </summary>
public sealed class BenchDatabase : IAsyncDisposable
{
    /// <summary>The environment variable holding the server's connection string.</summary>
    public const string ConnectionVariable = FirstCallContract.ConnectionVariable;

    /// <summary>A category with one hundred products and one hundred documents.</summary>
    public const string ReadCategory = "cat0";

    // Blog categories are named after their number of posts (p1, p20, p200); each post has ten comments and three tags.
    private const string Seed = """
        INSERT INTO bench.product (id, name, category, price, quantity)
        SELECT md5('product-' || c || '-' || i)::uuid, 'product-' || i, 'cat' || c, 9.99 + i, i
        FROM generate_series(0, 9) c, generate_series(0, 99) i;

        INSERT INTO bench.document (id, category, title, subtitle, summary, body, author_name, language, status,
            source, views, likes, words, revision, rating, price, published, created_at, updated_at)
        SELECT md5('document-' || c || '-' || i)::uuid, 'cat' || c, 'title-' || i, 'subtitle of ' || i,
            repeat('summary ', 20), repeat('text of the body ', 60), 'author-' || (i % 10), 'en', 'published', 'web',
            i * 3, i * 2, 1000 + i, 1, 4.5, 19.90, true, timestamptz '2026-01-01Z', timestamptz '2026-02-01Z'
        FROM generate_series(0, 9) c, generate_series(0, 99) i;

        INSERT INTO bench.author (id, name)
        SELECT md5('author-' || i)::uuid, 'author-' || i FROM generate_series(0, 9) i;

        INSERT INTO bench.post (id, title, category, author_id)
        SELECT md5('post-' || n || '-' || i)::uuid, 'post-' || i, 'p' || n, md5('author-' || (i % 10))::uuid
        FROM (VALUES (1), (20), (200)) sizes(n), LATERAL generate_series(0, n - 1) i;

        INSERT INTO bench.tag (id, post_id, label)
        SELECT md5(p.id::text || '-tag-' || j)::uuid, p.id, 'tag-' || j
        FROM bench.post p, generate_series(0, 2) j;

        INSERT INTO bench.comment (id, body, score, created_at, post_id, author_id)
        SELECT md5(p.id::text || '-comment-' || j)::uuid, 'comment ' || j || ' of ' || p.title,
            (j * 7 + length(p.title)) % 11, timestamptz '2026-01-01Z' + j * interval '1 minute', p.id,
            md5('author-' || ((j * 3) % 10))::uuid
        FROM bench.post p, generate_series(0, 9) j;

        CREATE INDEX IF NOT EXISTS bench_product_category ON bench.product (category);
        CREATE INDEX IF NOT EXISTS bench_document_category ON bench.document (category);
        CREATE INDEX IF NOT EXISTS bench_post_category ON bench.post (category);
        CREATE INDEX IF NOT EXISTS bench_tag_post ON bench.tag (post_id);
        CREATE INDEX IF NOT EXISTS bench_comment_post ON bench.comment (post_id, created_at);
        ANALYZE;
        """;

    private readonly Lazy<NHibernate.ISessionFactory> _nhibernate;

    private BenchDatabase(string connectionString)
    {
        Connections = NpgsqlDataSource.Create(connectionString);
        Goodb = GoodbPostgres.CreateSessionFactory(connectionString);

        var options = new DbContextOptionsBuilder<BenchDbContext>()
            .UseNpgsql(Connections)
            .EnableThreadSafetyChecks(false)
            .Options;

        Contexts = new PooledDbContextFactory<BenchDbContext>(options);
        _nhibernate = new(() => NHibernateModel.CreateSessionFactory(connectionString));
    }

    public ISessionFactory Goodb { get; }

    /// <summary>The pool Dapper.AOT and EF Core take their connections from.</summary>
    public NpgsqlDataSource Connections { get; }

    /// <summary>EF Core's pooled contexts.</summary>
    public PooledDbContextFactory<BenchDbContext> Contexts { get; }

    public NHibernate.ISessionFactory Nhibernate => _nhibernate.Value;

    public static string ConnectionString =>
        Environment.GetEnvironmentVariable(ConnectionVariable)
        ?? throw new InvalidOperationException(
            $"Set {ConnectionVariable} before starting a benchmark."
        );

    public async Task ExecuteAsync(string sql)
    {
        await using var command = Connections.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The rows of a query as text, to compare what two libraries left behind.</summary>
    public async Task<string> DumpAsync(string query)
    {
        await using var command = Connections.CreateCommand(query);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            var values = new object[reader.FieldCount];
            reader.GetValues(values);
            rows.Add(string.Join('|', values));
        }

        rows.Sort(StringComparer.Ordinal);

        return string.Join('\n', rows);
    }

    /// <summary>Adds the rows that the deletes consume: category <c>pool</c>, keys <c>Key("pool-" + i)</c>.</summary>
    public Task SeedPoolAsync(int count) =>
        ExecuteAsync(
            $"""
            INSERT INTO bench.product (id, name, category, price, quantity)
            SELECT md5('pool-' || i)::uuid, 'del', 'pool', 1.00, 1
            FROM generate_series(0, {count - 1}) i;
            ANALYZE bench.product;
            """
        );

    public async ValueTask DisposeAsync()
    {
        if (_nhibernate.IsValueCreated)
        {
            _nhibernate.Value.Dispose();
        }

        await Goodb.DisposeAsync();
        await Connections.DisposeAsync();
    }

    /// <summary>Same UUID PostgreSQL makes with <c>md5(name)::uuid</c>, so keys need no round trip.</summary>
    public static Guid Key(string name)
    {
        // Deterministic benchmark seed key matching PostgreSQL's md5(name)::uuid; not cryptographic.
#pragma warning disable CA5351
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(name));
#pragma warning restore CA5351

        return new Guid(hash, bigEndian: true);
    }

    public static async Task<BenchDatabase> CreateAsync()
    {
        var connectionString = ConnectionString;

        await using (var admin = new NpgsqlConnection(connectionString))
        {
            await admin.OpenAsync();

            await using var drop = new NpgsqlCommand("DROP SCHEMA IF EXISTS bench CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }

        await GoodbPostgres.EnsureCreatedAsync(connectionString);

        var database = new BenchDatabase(connectionString);
        await database.ExecuteAsync(Seed);

        return database;
    }
}
