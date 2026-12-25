using System.Text;
using Npgsql;

namespace Goodb.Testing.PostgreSql;

/// <summary>An empty database of its own in the <see cref="PostgresServer"/>, dropped when disposed.</summary>
public sealed class PostgresDatabase : IAsyncDisposable
{
    private readonly string _name;

    private PostgresDatabase(string name, string connectionString)
    {
        _name = name;
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    /// <summary>
    /// Runs a script with <c>psql</c>, which goes on after an error unless the script says otherwise, and returns what
    /// it wrote of errors.
    /// </summary>
    public async Task<string> RunWithPsqlAsync(string script)
    {
        var server = await PostgresServer.ContainerAsync();
        var path = $"/tmp/{_name}_{Guid.NewGuid():N}.sql";
        await server.CopyAsync(Encoding.UTF8.GetBytes(script), path);
        var user = new NpgsqlConnectionStringBuilder(ConnectionString).Username!;
        var run = await server.ExecAsync(["psql", "-U", user, "-d", _name, "-f", path]);

        return run.ExitCode == 0
            ? run.Stderr
            : throw new InvalidOperationException($"psql did not run the script: {run.Stderr}");
    }

    // FORCE ends the connections that the pools of the test still hold.
    public async ValueTask DisposeAsync() =>
        await RunOnServerAsync($"DROP DATABASE IF EXISTS {_name} WITH (FORCE)");

    public static async Task<PostgresDatabase> CreateAsync()
    {
        var name = $"test_{Guid.NewGuid():N}";
        await RunOnServerAsync($"CREATE DATABASE {name}");

        var server = await PostgresServer.ConnectionStringAsync();

        var connectionString = new NpgsqlConnectionStringBuilder(server)
        {
            Database = name,
        }.ConnectionString;

        return new PostgresDatabase(name, connectionString);
    }

    private static async Task RunOnServerAsync(string sql)
    {
        var server = await PostgresServer.ConnectionStringAsync();
        await using var connection = new NpgsqlConnection(server);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
