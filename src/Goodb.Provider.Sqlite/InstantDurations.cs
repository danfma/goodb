using Goodb.Abstractions.Mapping;
using Goodb.StoredValues;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// What the generated SQL asks of an instant and a number of seconds (126). <c>strftime()</c> keeps three digits after the
/// second, and gives NULL for an instant after the last one: here the six digits stay, and the statement fails. A NULL gives
/// NULL.
/// </summary>
internal static class InstantDurations
{
    public static void Register(SqliteConnection connection) =>
        DeterministicFunction.Register(
            connection,
            "goodb_add_seconds",
            arguments: 2,
            static (context, values) =>
                raw.sqlite3_result_text(
                    context,
                    StoredText.Moment(
                        Shifted(
                            StoredText.ReadMoment(
                                raw.sqlite3_value_text(values[0]).utf8_to_string()
                            ),
                            raw.sqlite3_value_int64(values[1])
                        )
                    )
                )
        );

    // The kind is for the text alone, which a LocalDateTime shares. No number moves the first and the last instant, and neither is the result of another one, as for a date (117).
    private static UtcInstant Shifted(DateTime instant, long seconds)
    {
        if (IsEndless(instant))
        {
            return UtcInstant.FromStored(instant);
        }

        // The hours of an Int have more ticks than a long.
        var ticks = instant.Ticks + (Int128)seconds * TimeSpan.TicksPerSecond;

        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            throw OutOfRange();
        }

        // The last microsecond is the last instant, so the result is judged as it is stored.
        var shifted = UtcInstant.FromStored(new DateTime((long)ticks, DateTimeKind.Utc));

        return IsEndless(shifted) ? throw OutOfRange() : shifted;
    }

    private static bool IsEndless(DateTime instant) =>
        instant == DateTime.MinValue || instant == DateTime.MaxValue;

    private static ArgumentOutOfRangeException OutOfRange() => new(null, "timestamp out of range");
}
