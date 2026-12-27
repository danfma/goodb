using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// <c>goodb_unique_violation</c>, which the generated SQL calls for an upsert that meets the primary key of a row which
/// is not that of its conflict target (023): it fails the statement as the constraint of the primary key does.
/// </summary>
internal static class UniqueViolation
{
    // Not deterministic: SQLite may compute a deterministic function of a constant before the branch that calls it.
    public static void Register(SqliteConnection connection)
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            "goodb_unique_violation",
            1,
            raw.SQLITE_UTF8,
            null,
            static (context, _, arguments) =>
            {
                raw.sqlite3_result_error(
                    context,
                    raw.sqlite3_value_text(arguments[0]).utf8_to_string()
                );

                raw.sqlite3_result_error_code(context, raw.SQLITE_CONSTRAINT_PRIMARYKEY);
            }
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }
}
