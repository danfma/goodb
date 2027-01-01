using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>The functions and the collation that the generated SQL calls, which every connection has to have.</summary>
internal static class ConnectionFunctions
{
    // A connection that is closed and reopened may or may not keep what it was given: asked of the connection of SQLite.
    private static readonly ConditionalWeakTable<sqlite3, object> Registered = [];

    /// <summary>For a connection that stays with the application, which may be given to one session after another.</summary>
    public static void RegisterOnce(SqliteConnection connection) =>
        Registered.GetValue(
            connection.Handle!,
            handle =>
            {
                Register(connection);

                return handle;
            }
        );

    public static void Register(SqliteConnection connection)
    {
        DecimalCollation.Register(connection);
        DecimalFunctions.Register(connection);
        DecimalAggregates.Register(connection);
        SinglePrecision.Register(connection);
        IntRange.Register(connection);
        SharedPartMismatch.Register(connection);
        UniqueViolation.Register(connection);
        ValueCollectionFunctions.Register(connection);
        JsonValueFunctions.Register(connection);
        WallClockFunctions.Register(connection);
        DateDays.Register(connection);
        InstantDurations.Register(connection);
        TextValueFunctions.Register(connection);
    }
}
