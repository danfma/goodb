using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>Goodb relies on foreign keys being enforced, on the connections that it opens and on the others.</summary>
internal static class ForeignKeys
{
    /// <exception cref="ArgumentException">The connection string turns foreign keys off.</exception>
    public static void ThrowIfRefused(string connectionString)
    {
        if (new SqliteConnectionStringBuilder(connectionString).ForeignKeys == false)
        {
            throw new ArgumentException(
                "Goodb enforces foreign keys: remove 'Foreign Keys=False' from the connection string.",
                nameof(connectionString)
            );
        }
    }

    /// <summary>Turns them on, on a connection that is open already.</summary>
    /// <exception cref="InvalidOperationException">
    /// They are off inside a transaction, where SQLite ignores the pragma and the application may already have written
    /// unchecked.
    /// </exception>
    public static void Enforce(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA foreign_keys";

        if (command.ExecuteScalar() is 1L)
        {
            return;
        }

        if (raw.sqlite3_get_autocommit(connection.Handle) == 0)
        {
            throw new InvalidOperationException(
                "Goodb enforces foreign keys, and foreign_keys is off on the connection. SQLite cannot turn it on inside "
                    + "a transaction: create a session, or run PRAGMA foreign_keys = ON, before beginning it."
            );
        }

        command.CommandText = "PRAGMA foreign_keys = ON";
        command.ExecuteNonQuery();
    }
}
