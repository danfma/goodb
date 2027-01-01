using Goodb.StoredValues;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// What the generated SQL asks of a date and a number of days (117). <c>date()</c> gives NULL for a day after the last of
/// the calendar, and a year 0 before the first: here the statement fails. A NULL gives NULL.
/// </summary>
internal static class DateDays
{
    public static void Register(SqliteConnection connection)
    {
        DeterministicFunction.Register(
            connection,
            "goodb_add_days",
            arguments: 2,
            static (context, values) =>
                raw.sqlite3_result_text(
                    context,
                    StoredText.Day(Later(DayOf(values[0]), raw.sqlite3_value_int64(values[1])))
                )
        );

        DeterministicFunction.Register(
            connection,
            "goodb_days_between",
            arguments: 2,
            static (context, values) =>
                raw.sqlite3_result_int64(context, Between(DayOf(values[0]), DayOf(values[1])))
        );
    }

    // No number moves the first and the last date, as PostgreSQL holds them as '-infinity' and 'infinity'. So neither is the
    // result of another one: their text is the same here, and the day would be one without an end from then on.
    private static DateOnly Later(DateOnly day, long days)
    {
        if (IsEndless(day))
        {
            return day;
        }

        var number = day.DayNumber + days;

        return number > DateOnly.MinValue.DayNumber && number < DateOnly.MaxValue.DayNumber
            ? DateOnly.FromDayNumber((int)number)
            : throw new ArgumentOutOfRangeException(null, "date out of range");
    }

    private static int Between(DateOnly last, DateOnly first) =>
        IsEndless(last) || IsEndless(first)
            ? throw new ArgumentOutOfRangeException(null, "cannot subtract infinite dates")
            : last.DayNumber - first.DayNumber;

    private static bool IsEndless(DateOnly day) =>
        day == DateOnly.MinValue || day == DateOnly.MaxValue;

    private static DateOnly DayOf(sqlite3_value value) =>
        StoredText.ReadDay(raw.sqlite3_value_text(value).utf8_to_string());
}
