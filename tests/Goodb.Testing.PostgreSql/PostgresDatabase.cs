using System.Text;
using Npgsql;

namespace Goodb.Testing.PostgreSql;

/// <summary>
/// A database of its own in the <see cref="PostgresServer"/>, dropped when disposed: empty, or a copy of a
/// <see cref="PostgresTemplate"/>.
/// </summary>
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

    /// <summary>Drops the database, and closes the connections to it that the pool still holds.</summary>
    /// <remarks>
    /// The server ends them by itself with FORCE, which the pool does not notice: the sockets of every test stayed open,
    /// until the proxy of Docker, which has a limit of open files, died and no test after it reached the server.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        await ClearPoolAsync();

        // For those of a pool of another connection string.
        await RunOnServerAsync($"DROP DATABASE IF EXISTS {_name} WITH (FORCE)");
    }

    /// <summary>
    /// Ends the connections to the database and lets nobody connect again: PostgreSQL copies no database that somebody
    /// is connected to.
    /// </summary>
    internal async Task CloseToConnectionsAsync()
    {
        await ClearPoolAsync();
        await RunOnServerAsync($"ALTER DATABASE {_name} WITH ALLOW_CONNECTIONS false");

        // For those of a pool of another connection string.
        await RunOnServerAsync(
            $"SELECT pg_terminate_backend(pid, 5000) FROM pg_stat_activity WHERE datname = '{_name}'"
        );
    }

    /// <summary>Another database with all that is in this one, which has to be closed to connections.</summary>
    /// <remarks>
    /// The files are copied as they are. The default of PostgreSQL writes each page to its log too, which is meant for a
    /// server that has much else to write.
    /// </remarks>
    internal Task<PostgresDatabase> CopyAsync() =>
        CreateAsync($"TEMPLATE {_name} STRATEGY FILE_COPY");

    private async Task ClearPoolAsync()
    {
        await using var pooled = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(pooled);
    }

    /// <summary>An empty database.</summary>
    public static Task<PostgresDatabase> CreateAsync() => CreateAsync(options: string.Empty);

    private static async Task<PostgresDatabase> CreateAsync(string options)
    {
        var name = $"test_{Guid.NewGuid():N}";
        await RunOnServerAsync($"CREATE DATABASE {name} {options}");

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
