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
    public static DatabaseTarget Required(string? option) =>
        ConnectionOf(option) is { Length: > 0 } connection
            ? Of(connection)
            : throw new CommandFailedException(
                $"No database connection. Pass --connection or set {Variable}."
            );

    /// <summary>
    /// For who writes about a database that is there: a SQLite file that is not, which an opening would create, is refused.
    /// </summary>
    /// <exception cref="CommandFailedException">No connection was given, or it names no database.</exception>
    public static DatabaseTarget Existing(string? option)
    {
        var target = Required(option);

        if (target.Database is not SqliteMigrationDatabase)
        {
            return target;
        }

        var database = ExistingSqliteDatabase.Of(ConnectionOf(option)!);

        return database.IsAbsent
            ? throw new CommandFailedException(
                $"There is no database '{database.Name}'. Nothing was recorded, and no file was created."
            )
            : Of(database.ConnectionString);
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

        return database.IsAbsent
            ? (Of("Data Source=:memory:"), database.Name)
            : (Of(database.ConnectionString), null);
    }

    public static DatabaseTarget Of(string connection) =>
        IsSqlite(connection)
            ? new(SqliteMigrationDatabase.Instance, GoodbSqlite.CreateDataSource(connection))
            : new(PostgreSqlMigrationDatabase.Instance, GoodbPostgres.CreateDataSource(connection));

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
