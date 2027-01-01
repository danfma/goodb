using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// A function of a connection that gives the same result for the same values, so an index and a constraint may call it. A
/// NULL gives NULL, and an exception fails the statement with its message.
/// </summary>
internal static class DeterministicFunction
{
    /// <summary><paramref name="answer"/> gives the context its result, from values of which none is NULL.</summary>
    public static void Register(
        SqliteConnection connection,
        string name,
        int arguments,
        Action<sqlite3_context, sqlite3_value[]> answer
    )
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            name,
            arguments,
            raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC,
            answer,
            static (context, answer, values) =>
                Answer(context, values, (Action<sqlite3_context, sqlite3_value[]>)answer)
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    // SQLite calls this from native code, so whatever goes wrong becomes the error of the statement.
    private static void Answer(
        sqlite3_context context,
        sqlite3_value[] values,
        Action<sqlite3_context, sqlite3_value[]> answer
    )
    {
        try
        {
            if (values.Any(static x => raw.sqlite3_value_type(x) == raw.SQLITE_NULL))
            {
                raw.sqlite3_result_null(context);

                return;
            }

            answer(context, values);
        }
        catch (Exception exception)
        {
            raw.sqlite3_result_error(context, exception.Message);
        }
    }
}
