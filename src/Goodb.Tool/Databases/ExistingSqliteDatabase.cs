using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace Goodb.Tool.Databases;

/// <summary>The database that a SQLite connection string names, opened so that none is created.</summary>
internal sealed class ExistingSqliteDatabase
{
    private const int CannotOpen = 14;

    private readonly SqliteConnectionStringBuilder _connection;

    private ExistingSqliteDatabase(SqliteConnectionStringBuilder connection) =>
        _connection = connection;

    /// <summary>The path or the URI of the database.</summary>
    public string Name => _connection.DataSource;

    /// <summary>The connection that was given, without the leave to create.</summary>
    public string ConnectionString => _connection.ConnectionString;

    public static ExistingSqliteDatabase Of(string connection)
    {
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

        return new ExistingSqliteDatabase(given);
    }

    /// <summary>
    /// Opens it to see what is there. Absent only where it is proven that there is no file: any other failure to open is
    /// thrown as it is.
    /// </summary>
    public SqlitePresence Look()
    {
        using var connection = new SqliteConnection(ConnectionString);

        try
        {
            connection.Open();
        }
        catch (SqliteException failure)
            when (failure.SqliteErrorCode == CannotOpen && IsAbsentPath(Name))
        {
            return SqlitePresence.Absent;
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT file FROM pragma_database_list WHERE name = 'main'";

        // One in memory, and the temporary one that an empty name gives, have no file.
        return command.ExecuteScalar() is string { Length: > 0 }
            ? SqlitePresence.Kept
            : SqlitePresence.Fleeting;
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

    private static bool IsUri(string dataSource) =>
        dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    // The mode stands after the '?', and a file may have the same text in its name.
    private static string WithoutCreating(string uri)
    {
        var query = uri.IndexOf('?');

        return query < 0 ? uri : uri[..query] + uri[query..].Replace("mode=rwc", "mode=rw");
    }
}
