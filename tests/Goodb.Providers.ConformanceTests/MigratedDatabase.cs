using Goodb.Abstractions.Migrations;
using Goodb.Migrations;
using Goodb.Provider.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>An empty PostgreSQL database and the migrations directory that evolves it.</summary>
internal sealed class MigratedDatabase : IAsyncDisposable
{
    private readonly PostgreSqlContainer _container;

    private MigratedDatabase(PostgreSqlContainer container) => _container = container;

    public string ConnectionString => _container.GetConnectionString();

    public string MigrationsDirectory { get; } =
        Path.Combine(Path.GetTempPath(), "goodb_mig_" + Guid.NewGuid().ToString("N"));

    public static async Task<MigratedDatabase> StartAsync()
    {
        var container = new PostgreSqlBuilder("postgres:16-alpine").Build();
        await container.StartAsync();

        return new MigratedDatabase(container);
    }

    /// <summary>Records the change to <paramref name="schema"/> as the next migration.</summary>
    public CreateResult Capture(SchemaSnapshot schema) =>
        MigrationRunner.Create(schema, MigrationsDirectory, "step");

    public async Task<ApplyResult> ApplyAsync(bool allowDestructive = false)
    {
        await using var dataSource = GoodbPostgres.CreateDataSource(ConnectionString);

        return await MigrationRunner.ApplyAsync(dataSource, MigrationsDirectory, allowDestructive);
    }

    /// <summary>The first column of each row.</summary>
    public async Task<List<string>> QueryAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        if (Directory.Exists(MigrationsDirectory))
        {
            Directory.Delete(MigrationsDirectory, recursive: true);
        }

        await _container.DisposeAsync();
    }
}
