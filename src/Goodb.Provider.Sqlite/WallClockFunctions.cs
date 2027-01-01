using System.Text;
using Goodb.Abstractions.Mapping;
using Goodb.StoredValues;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// What the generated SQL asks of an instant and of a time on a wall (093), and SQLite has no function for. A NULL gives
/// NULL, and a name that is no time zone fails the statement.
/// </summary>
internal static class WallClockFunctions
{
    public static void Register(SqliteConnection connection)
    {
        // A time alone is compared with the text of a column of times, so it is written as one.
        Create(
            connection,
            "goodb_time_of_day",
            arguments: 1,
            static texts => StoredText.Time(TimeOnly.FromDateTime(StoredText.ReadMoment(texts[0])))
        );

        Create(
            connection,
            "goodb_in_zone",
            arguments: 2,
            static texts =>
            {
                var instant = StoredText.ReadMoment(texts[0]);
                var local = TimeZoneInfo.ConvertTimeFromUtc(instant, ZoneNames.Find(texts[1]));

                return StoredText.Moment(
                    WallClockDateTime.From(DateTime.SpecifyKind(local, DateTimeKind.Unspecified))
                );
            }
        );

        Create(
            connection,
            "goodb_instant",
            arguments: 3,
            static texts =>
            {
                var day = StoredText.ReadDay(texts[0]);
                var time = StoredText.ReadTime(texts[1]);

                return StoredText.Moment(
                    UtcInstant.FromStored(PlaceInstant.Of(day, time, ZoneNames.Find(texts[2])))
                );
            }
        );
    }

    private static void Create(
        SqliteConnection connection,
        string name,
        int arguments,
        Func<string[], string> compute
    )
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            name,
            arguments,
            raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC,
            compute,
            static (context, compute, values) =>
                Answer(context, values, (Func<string[], string>)compute)
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    // SQLite calls this from native code, so whatever goes wrong becomes the error of the statement.
    private static void Answer(
        sqlite3_context context,
        sqlite3_value[] values,
        Func<string[], string> compute
    )
    {
        try
        {
            if (values.Any(static x => raw.sqlite3_value_type(x) == raw.SQLITE_NULL))
            {
                raw.sqlite3_result_null(context);

                return;
            }

            var texts = Array.ConvertAll(
                values,
                static x => Encoding.UTF8.GetString(raw.sqlite3_value_blob(x))
            );

            raw.sqlite3_result_text(context, compute(texts));
        }
        catch (Exception exception)
        {
            raw.sqlite3_result_error(context, exception.Message);
        }
    }
}
