using System.Runtime.CompilerServices;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Whether a statement is running on a connection, as that of a reader that has rows left. The driver does not say, but
/// SQLite refuses to replace a function while one runs, so the probe is a function that is replaced.
/// </summary>
internal static class ReaderProbe
{
    private static readonly ConditionalWeakTable<sqlite3, object> Registered = [];

    public static bool IsRunning(sqlite3 connection)
    {
        // The first registration replaces nothing, and would be taken also while a statement runs.
        Registered.GetValue(
            connection,
            static x =>
            {
                Replace(x);

                return x;
            }
        );

        return Replace(connection) == raw.SQLITE_BUSY;
    }

    private static int Replace(sqlite3 connection) =>
        raw.sqlite3_create_function(
            connection,
            "goodb_reader_probe",
            0,
            raw.SQLITE_UTF8,
            null,
            static (context, _, _) => raw.sqlite3_result_null(context)
        );
}
