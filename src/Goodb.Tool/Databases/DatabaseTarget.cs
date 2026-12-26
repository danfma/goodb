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
using Goodb.Tool.Presentation;
using Microsoft.Data.Sqlite;

namespace Goodb.Tool.Databases;

/// <summary>The database that a connection string names: what kind it is, and the way to it.</summary>
internal sealed record DatabaseTarget(IMigrationDatabase Database, IDataSource DataSource)
    : IAsyncDisposable
{
    private const string Variable = "GOODB_DB";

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
    /// is read in its place.
    /// </summary>
    public static DatabaseTarget ForReading(string connection)
    {
        if (!IsSqlite(connection) || MissingFileOf(connection) is not { } file)
        {
            return Of(connection);
        }

        ProblemPresenter.Warn([$"There is no database '{file}': nothing is applied to it."]);

        return Of("Data Source=:memory:");
    }

    public static DatabaseTarget Of(string connection) =>
        IsSqlite(connection)
            ? new(SqliteMigrationDatabase.Instance, GoodbSqlite.CreateDataSource(connection))
            : new(PostgreSqlMigrationDatabase.Instance, GoodbPostgres.CreateDataSource(connection));

    // Null for a database that is no file, or whose file is there. A URI is left to SQLite, which reads it.
    private static string? MissingFileOf(string connection)
    {
        var given = new SqliteConnectionStringBuilder(connection);
        var path = given.DataSource;

        var isFile =
            given.Mode != SqliteOpenMode.Memory
            && path.Length > 0
            && path != ":memory:"
            && !path.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith('|');

        return isFile && !File.Exists(path) ? Path.GetFullPath(path) : null;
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
