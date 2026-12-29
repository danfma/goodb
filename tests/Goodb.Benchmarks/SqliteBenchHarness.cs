using Goodb.Abstractions.Sessions;
using Goodb.Benchmarks.Peers;
using Goodb.Benchmarks.Schema.Bench;
using Goodb.Provider.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Goodb.Benchmarks;

/// <summary>
/// Owns one shared in-memory SQLite database for a benchmark class and seeds it identically for every
/// library. Goodb's generator owns the DDL: <see cref="GoodbSqlite.EnsureCreatedAsync(string,System.Threading.CancellationToken)"/>
/// creates <c>bench.product</c>, and the kept-alive session factory holds the shared-cache database alive
/// for the suite's lifetime. Dapper.AOT, EF Core and NHibernate bind to the same table through their own connections.
/// </summary>
public sealed class SqliteBenchHarness : IAsyncDisposable
{
    public const int SeedCount = 1000;
    public const int CategoryCount = 10;

    private readonly ISessionFactory _goodbFactory;
    private readonly Lazy<NHibernate.ISessionFactory> _nhibernate;

    private SqliteBenchHarness(
        string connectionString,
        ISessionFactory goodbFactory,
        DbContextOptions<BenchDbContext> efOptions,
        Guid readKey,
        string readCategory,
        Guid updateKey
    )
    {
        ConnectionString = connectionString;
        _goodbFactory = goodbFactory;
        Contexts = new PooledDbContextFactory<BenchDbContext>(efOptions);
        _nhibernate = new(() => NHibernateModel.CreateSessionFactory(connectionString));
        ReadKey = readKey;
        ReadCategory = readCategory;
        UpdateKey = updateKey;
    }

    public string ConnectionString { get; }

    public Guid ReadKey { get; }

    public string ReadCategory { get; }

    public Guid UpdateKey { get; }

    public PooledDbContextFactory<BenchDbContext> Contexts { get; }

    public NHibernate.ISessionFactory Nhibernate => _nhibernate.Value;

    public ValueTask<ISession> OpenGoodbSessionAsync() => _goodbFactory.OpenSessionAsync();

    public async Task<SqliteConnection> OpenConnectionAsync()
    {
        var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        return connection;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The rows of a query as text, to compare what two libraries left behind.</summary>
    public async Task<string> DumpAsync(string query)
    {
        await using var connection = await OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = query;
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

    /// <summary>Adds the rows that the deletes consume: category <c>pool</c>, keys <see cref="PoolKey"/>.</summary>
    public async Task SeedPoolAsync(int count)
    {
        await using var connection = await OpenConnectionAsync();
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText =
            "INSERT INTO \"bench.product\" (id, name, category, price, quantity) VALUES (@id, 'del', 'pool', 1, 1)";

        var parameter = command.CreateParameter();
        parameter.ParameterName = "@id";
        command.Parameters.Add(parameter);

        for (var i = 0; i < count; i++)
        {
            parameter.Value = PoolKey(i);
            await command.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    public ValueTask DisposeAsync()
    {
        if (_nhibernate.IsValueCreated)
        {
            _nhibernate.Value.Dispose();
        }

        return _goodbFactory.DisposeAsync();
    }

    public static Guid PoolKey(int index) => new(index, 1, 1, 0, 0, 0, 0, 0, 0, 0, 1);

    public static async ValueTask<SqliteBenchHarness> CreateAsync()
    {
        var connectionString = $"Data Source=bench_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";

        // Create the factory first so its keep-alive connection holds the in-memory database alive while the
        // schema is applied and across every session the benchmarks open.
        var goodbFactory = GoodbSqlite.CreateSessionFactory(connectionString);
        await GoodbSqlite.EnsureCreatedAsync(connectionString).ConfigureAwait(false);

        var efOptions = new DbContextOptionsBuilder<BenchDbContext>()
            .UseSqlite(connectionString)
            .EnableThreadSafetyChecks(false)
            .Options;

        var categories = new string[CategoryCount];

        for (var c = 0; c < CategoryCount; c++)
        {
            categories[c] = $"cat{c}";
        }

        var rng = new Random(20260526);
        var updateKey = Guid.NewGuid();
        var readKey = Guid.NewGuid();

        await using (var session = await goodbFactory.OpenSessionAsync().ConfigureAwait(false))
        {
            await using var seeding = await session.BeginTransactionAsync().ConfigureAwait(false);

            await session
                .CreateProduct(readKey, "seed-0", categories[0], 9.99m, 1)
                .ConfigureAwait(false);

            for (var i = 1; i < SeedCount; i++)
            {
                await session
                    .CreateProduct(
                        Guid.NewGuid(),
                        $"seed-{i}",
                        categories[rng.Next(CategoryCount)],
                        Math.Round((decimal)(rng.NextDouble() * 1000), 2),
                        rng.Next(1, 1000)
                    )
                    .ConfigureAwait(false);
            }

            // The row the updates change, outside the category the filtered read takes.
            await session
                .CreateProduct(updateKey, "update-scratch", "scratch", 1m, 1)
                .ConfigureAwait(false);

            await seeding.CommitAsync().ConfigureAwait(false);
        }

        return new SqliteBenchHarness(
            connectionString,
            goodbFactory,
            efOptions,
            readKey,
            categories[0],
            updateKey
        );
    }
}
