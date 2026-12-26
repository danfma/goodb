using Goodb.Abstractions.Sessions;
using Goodb.SharedParts;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// <c>goodb_shared_part_mismatch</c>, which the generated SQL calls for a row whose shared member is not that of the key
/// written to it (040): it fails the statement, which SQLite then undoes whole.
/// </summary>
internal static class SharedPartMismatch
{
    // Not deterministic: SQLite may compute a deterministic function of a constant before the branch that calls it.
    public static void Register(SqliteConnection connection)
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            "goodb_shared_part_mismatch",
            1,
            raw.SQLITE_UTF8,
            null,
            static (context, _, arguments) =>
                raw.sqlite3_result_error(
                    context,
                    raw.sqlite3_value_text(arguments[0]).utf8_to_string()
                )
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    public static SharedPartMismatchException? Of(SqliteException failure) =>
        failure.SqliteErrorCode == raw.SQLITE_ERROR
        && SharedPartMarker.Read(failure.Message) is var (entity, reference, member)
            ? new SharedPartMismatchException(entity, reference, member, failure)
            : null;
}
