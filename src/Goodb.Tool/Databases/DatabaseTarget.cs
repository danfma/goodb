using System;
using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Tool.CommandLine;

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
    public static DatabaseTarget Required(string? option) => Of(RequiredConnection(option));

    /// <summary>
    /// For who writes about a database that is there: a SQLite file that is not, which an opening would create, is refused,
    /// and so is a database that goes with the process.
    /// </summary>
    /// <exception cref="CommandFailedException">No connection was given, or it names no such database.</exception>
    public static DatabaseTarget Existing(string? option)
    {
        var connection = RequiredConnection(option);

        if (!IsSqlite(connection))
        {
            return Of(connection);
        }

        var database = ExistingSqliteDatabase.Of(connection);

        return database.Look() switch
        {
            SqlitePresence.Kept => Of(database.ConnectionString),
            SqlitePresence.Fleeting => throw new CommandFailedException(
                "The connection names no SQLite file, so nothing that is recorded would stay. Nothing was recorded."
            ),
            _ => throw new CommandFailedException(
                $"There is no database '{database.Name}'. Nothing was recorded, and no file was created."
            ),
        };
    }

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

        var database = ExistingSqliteDatabase.Of(connection);

        return database.Look() == SqlitePresence.Absent
            ? (Of("Data Source=:memory:"), database.Name)
            : (Of(database.ConnectionString), null);
    }

    public static DatabaseTarget Of(string connection) =>
        IsSqlite(connection)
            ? new(SqliteMigrationDatabase.Instance, GoodbSqlite.CreateDataSource(connection))
            : new(PostgreSqlMigrationDatabase.Instance, GoodbPostgres.CreateDataSource(connection));

    private static string RequiredConnection(string? option) =>
        ConnectionOf(option) is { Length: > 0 } connection
            ? connection
            : throw new CommandFailedException(
                $"No database connection. Pass --connection or set {Variable}."
            );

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

        // A key without a value is left out, as of an empty variable.
        if (keys.Count == 0)
        {
            throw new CommandFailedException("The connection string names no database.");
        }

        return keys.ContainsKey("Data Source")
            || keys.ContainsKey("DataSource")
            || keys.ContainsKey("Filename");
    }
}
