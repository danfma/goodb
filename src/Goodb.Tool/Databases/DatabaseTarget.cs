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
    /// For who only reads. SQLite is opened so that it creates no file. Where a path names none, a database in memory,
    /// which has no history either, is read in its place, and the path is given to be told.
    /// </summary>
    public static (DatabaseTarget Target, string? Missing) ForReading(string connection)
    {
        if (!IsSqlite(connection))
        {
            return (Of(connection), null);
        }

        var given = new SqliteConnectionStringBuilder(connection);

        if (given.Mode == SqliteOpenMode.ReadWriteCreate)
        {
            given.Mode = SqliteOpenMode.ReadWrite;
        }

        // A URI that asks to create is refused by an opening that may not.
        if (IsUri(given.DataSource))
        {
            given.DataSource = WithoutCreating(given.DataSource);
        }

        return CanBeOpened(given)
            ? (Of(given.ConnectionString), null)
            : (Of("Data Source=:memory:"), given.DataSource);
    }

    public static DatabaseTarget Of(string connection) =>
        IsSqlite(connection)
            ? new(SqliteMigrationDatabase.Instance, GoodbSqlite.CreateDataSource(connection))
            : new(PostgreSqlMigrationDatabase.Instance, GoodbPostgres.CreateDataSource(connection));

    // False only where it is proven that there is no file: any other failure to open is told as it is.
    private static bool CanBeOpened(SqliteConnectionStringBuilder given)
    {
        const int cannotOpen = 14;
        using var probe = new SqliteConnection(given.ConnectionString);

        try
        {
            probe.Open();
        }
        catch (SqliteException failure)
            when (failure.SqliteErrorCode == cannotOpen && IsAbsentPath(given.DataSource))
        {
            return false;
        }

        return true;
    }

    // Only SQLite and its provider know which file a URI or |DataDirectory| names, so of those nothing is proven.
    private static bool IsAbsentPath(string dataSource)
    {
        if (
            IsUri(dataSource)
            || dataSource.Contains("|DataDirectory|", StringComparison.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        // File.Exists is false also of a file in a directory that may not be read.
        try
        {
            File.GetAttributes(dataSource);
        }
        catch (Exception failure)
            when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    // The mode stands after the '?', and a file may have the same text in its name.
    private static string WithoutCreating(string uri)
    {
        var query = uri.IndexOf('?');

        return query < 0 ? uri : uri[..query] + uri[query..].Replace("mode=rwc", "mode=rw");
    }

    private static bool IsUri(string dataSource) =>
        dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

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
