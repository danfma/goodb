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
    /// <param name="script">The text that <c>psql</c> reads.</param>
    /// <param name="role">Who runs it; null for the user of the connection.</param>
    /// <param name="stopsAtAnError">Whether <c>psql</c> runs with <c>ON_ERROR_STOP</c>.</param>
    public async Task<string> RunWithPsqlAsync(
        string script,
        string? role = null,
        bool stopsAtAnError = false
    )
    {
        var server = await PostgresServer.ContainerAsync();
        var path = $"/tmp/{_name}_{Guid.NewGuid():N}.sql";
        await server.CopyAsync(Encoding.UTF8.GetBytes(script), path);
        var user = role ?? new NpgsqlConnectionStringBuilder(ConnectionString).Username!;
        var stop = "ON_ERROR_STOP=" + (stopsAtAnError ? "1" : "0");

        var run = await server.ExecAsync(["psql", "-v", stop, "-U", user, "-d", _name, "-f", path]);

        // With ON_ERROR_STOP, psql ends with 3 at the first error of the script.
        return run.ExitCode == 0 || (stopsAtAnError && run.ExitCode == 3)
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
