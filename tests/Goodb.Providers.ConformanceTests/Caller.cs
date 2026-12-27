using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The application that already has a connection of its own (051): it opens it, begins and ends its transactions and
/// writes to a table of its own with the driver.
/// </summary>
internal sealed class Caller : IAsyncDisposable
{
    private Caller(DbConnection connection) => Connection = connection;

    public DbConnection Connection { get; }

    public DbTransaction? Transaction { get; private set; }

    public static async Task<Caller> ConnectAsync(ProviderHarness harness, string provider)
    {
        await harness.ExecuteAsync("CREATE TABLE IF NOT EXISTS caller_note (body text NOT NULL)");

        return await OpenAsync(harness, provider);
    }

    public static async Task<Caller> OpenAsync(ProviderHarness harness, string provider)
    {
        var connection =
            provider == "postgres"
                ? (DbConnection)new NpgsqlConnection(harness.ConnectionString)
                : new SqliteConnection(harness.ConnectionString);

        await connection.OpenAsync();

        return new Caller(connection);
    }

    public static async Task<IReadOnlyList<string>> NotesAsync(ProviderHarness harness) =>
        await harness.RowsAsync("SELECT body FROM caller_note ORDER BY body");

    public async Task BeginAsync() => Transaction = await Connection.BeginTransactionAsync();

    public async Task CommitAsync()
    {
        await Transaction!.CommitAsync();
        await EndAsync();
    }

    public async Task RollbackAsync()
    {
        await Transaction!.RollbackAsync();
        await EndAsync();
    }

    /// <summary>Leaves the transaction without saying how it ends, which rolls it back.</summary>
    public Task AbandonAsync() => EndAsync();

    /// <summary>A session of Goodb over the connection, in its transaction when there is one.</summary>
    public ISession Session(ILoggerFactory? loggerFactory = null) =>
        Connection is NpgsqlConnection postgres
            ? GoodbPostgres.CreateSession(
                postgres,
                (NpgsqlTransaction?)Transaction,
                new PostgreSqlOptions { LoggerFactory = loggerFactory }
            )
            : GoodbSqlite.CreateSession(
                (SqliteConnection)Connection,
                (SqliteTransaction?)Transaction,
                new SqliteOptions { LoggerFactory = loggerFactory }
            );

    public DbCommand Command(string sql)
    {
        var command = Connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = Transaction;

        return command;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var command = Command(sql);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<object?> ScalarAsync(string sql)
    {
        await using var command = Command(sql);

        return await command.ExecuteScalarAsync();
    }

    public Task NoteAsync(string body) =>
        ExecuteAsync($"INSERT INTO caller_note (body) VALUES ('{body}')");

    public async ValueTask DisposeAsync()
    {
        await EndAsync();
        await Connection.DisposeAsync();
    }

    private async Task EndAsync()
    {
        if (Transaction is { } transaction)
        {
            Transaction = null;
            await transaction.DisposeAsync();
        }
    }
}
