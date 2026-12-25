using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// <c>goodb_int</c>: a whole number that fails beyond the range of <c>int</c>, which the generated SQL calls around a
/// sum that is an <c>Int</c> (026). SQLite adds in 64 bits, and a sum that only a condition reads would pass as it is.
/// A NULL gives NULL.
/// </summary>
internal static class IntRange
{
    public static void Register(SqliteConnection connection)
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            "goodb_int",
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

                var value = raw.sqlite3_value_int64(arguments[0]);

                if (value is < int.MinValue or > int.MaxValue)
                {
                    raw.sqlite3_result_error(context, "integer out of range");
                    return;
                }

                raw.sqlite3_result_int64(context, value);
            }
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }
}
