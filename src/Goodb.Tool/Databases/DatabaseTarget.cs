using System;
using System.Data.Common;
using System.IO;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Tool.CommandLine;
using Microsoft.Data.Sqlite;

namespace Goodb.Tool.Databases;

/// <summary>The database that a connection string names: what kind it is, and the way to it.</summary>
internal sealed record DatabaseTarget(IMigrationDatabase Database, IDataSource DataSource)
    : IAsyncDisposable
{
    private const string Variable = "GOODB_DB";

    private const string UriScheme = "file:";

    public System.Threading.Tasks.ValueTask DisposeAsync() => DataSource.DisposeAsync();

    /// <summary>The connection of <c>--connection</c> or <c>GOODB_DB</c>, or null.</summary>
    public static string? ConnectionOf(string? option) =>
        option ?? Environment.GetEnvironmentVariable(Variable);

    /// <exception cref="CommandFailedException">No connection was given.</exception>
    public static DatabaseTarget Required(string? option) =>
        ConnectionOf(option) is { Length: > 0 } connection
            ? Of(connection)
            : throw new CommandFailedException(
                $"No database connection. Pass --connection or set {Variable}."
            );

    /// <summary>
    /// For who only reads. A SQLite file that is not there is not created: one in memory, which has no history either,
    /// is read in its place, and the path of the file is given to be told.
    /// </summary>
    public static (DatabaseTarget Target, string? MissingFile) ForReading(string connection) =>
        IsSqlite(connection) && MissingFileOf(connection) is { } file
            ? (Of("Data Source=:memory:"), file)
            : (Of(connection), null);

    public static DatabaseTarget Of(string connection) =>
        IsSqlite(connection)
            ? new(SqliteMigrationDatabase.Instance, GoodbSqlite.CreateDataSource(connection))
            : new(PostgreSqlMigrationDatabase.Instance, GoodbPostgres.CreateDataSource(connection));

    // Null for a database that is no file, or whose file is there. '|DataDirectory|' is left to the driver.
    private static string? MissingFileOf(string connection)
    {
        var given = new SqliteConnectionStringBuilder(connection);
        var path = given.DataSource;

        var isInMemory =
            given.Mode == SqliteOpenMode.Memory
            || path.Contains("mode=memory", StringComparison.OrdinalIgnoreCase);

        if (path.StartsWith(UriScheme, StringComparison.OrdinalIgnoreCase))
        {
            path = PathOfUri(path);
        }

        var isFile =
            !isInMemory
            && path.Length > 0
            && path != ":memory:"
            && !path.StartsWith("|DataDirectory|", StringComparison.OrdinalIgnoreCase);

        return isFile && !File.Exists(path) ? Path.GetFullPath(path) : null;
    }

    // 'file:path', 'file:///path' or 'file://localhost/path', with what follows '?' as options.
    private static string PathOfUri(string uri)
    {
        var rest = uri[UriScheme.Length..];
        var options = rest.IndexOf('?', StringComparison.Ordinal);
        var path = Uri.UnescapeDataString(options < 0 ? rest : rest[..options]);

        return
            path.StartsWith("//", StringComparison.Ordinal)
            && path.IndexOf('/', 2) is >= 0 and var at
            ? path[at..]
            : path;
    }

    // SQLite names its database by one of these keys, anywhere in the string, and PostgreSQL has none of them.
    private static bool IsSqlite(string connection)
    {
        // A PostgreSQL URI has no keys to read.
        if (
            connection.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            || connection.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        var keys = new DbConnectionStringBuilder { ConnectionString = connection };

        return keys.ContainsKey("Data Source")
            || keys.ContainsKey("DataSource")
            || keys.ContainsKey("Filename");
    }
}
