using Goodb.Testing.PostgreSql;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// A real database that the tool is pointed at, PostgreSQL or a SQLite file, and what it then holds.
/// </summary>
public sealed class ToolDatabase : IAsyncDisposable
{
    public const string PostgreSql = "postgres";
    public const string Sqlite = "sqlite";

    private readonly PostgresDatabase? _postgres;
    private readonly string? _file;

    private ToolDatabase(PostgresDatabase? postgres, string? file)
    {
        _postgres = postgres;
        _file = file;
    }

    public string ConnectionString =>
        _postgres?.ConnectionString ?? $"Data Source={_file};Pooling=False";

    public bool IsSqlite => _file is not null;

    public static async Task<ToolDatabase> CreateAsync(string provider) =>
        provider == Sqlite
            ? new(null, Path.Combine(Path.GetTempPath(), $"goodb_tool_{Guid.NewGuid():N}.db"))
            : new(await PostgresDatabase.CreateAsync(), null);

    /// <summary>A table of a module, as SQL names it.</summary>
    public string Table(string module, string name) =>
        IsSqlite ? $"\"{module}.{name}\"" : $"\"{module}\".\"{name}\"";

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a script of PostgreSQL with <c>psql</c> up to its first error, and gives what it said of it.</summary>
    public Task<string> RunWithPsqlAsync(string script) =>
        _postgres!.RunWithPsqlAsync(script, stopsAtAnError: true);

    /// <summary>Each row as its values joined by <c>|</c>, a null as <c>null</c>.</summary>
    public async Task<List<string>> RowsAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();

        while (await reader.ReadAsync())
        {
            rows.Add(
                string.Join(
                    '|',
                    Enumerable
                        .Range(0, reader.FieldCount)
                        .Select(x => reader.IsDBNull(x) ? "null" : reader.GetValue(x).ToString())
                )
            );
        }

        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        if (_postgres is not null)
        {
            await _postgres.DisposeAsync();
        }
        else
        {
            File.Delete(_file!);
            File.Delete(_file + ".goodb-lock");
        }
    }

    private async Task<System.Data.Common.DbConnection> OpenAsync()
    {
        System.Data.Common.DbConnection connection = IsSqlite
            ? new SqliteConnection(ConnectionString)
            : new NpgsqlConnection(ConnectionString);

        await connection.OpenAsync();

        return connection;
    }
}
