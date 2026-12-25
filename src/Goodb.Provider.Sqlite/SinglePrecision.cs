using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// <c>goodb_single</c>: a whole number rounded to single precision, which the generated SQL calls where C# converts an
/// <c>int</c> or a <c>long</c> to <c>float</c>. SQLite has double precision alone. A NULL gives NULL.
/// </summary>
internal static class SinglePrecision
{
    public static void Register(SqliteConnection connection)
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            "goodb_single",
            1,
            raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC,
            null,
            static (context, _, arguments) =>
            {
                if (raw.sqlite3_value_type(arguments[0]) == raw.SQLITE_NULL)
                {
                    raw.sqlite3_result_null(context);
                    return;
                }

                raw.sqlite3_result_double(context, (float)raw.sqlite3_value_int64(arguments[0]));
            }
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }
}
