using System.Globalization;
using Goodb.Abstractions.Mapping;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>
/// How a date and time is stored in SQLite: text of one fixed width, so that the order of the texts is the order of
/// the values. An instant is written in UTC, and <c>std::now()</c> is rendered to the same format.
/// </summary>
internal static class SqliteDateTimeText
{
    private const string Format = "yyyy-MM-dd HH:mm:ss.ffffff";

    public static string Write(UtcInstant instant) => Text(instant.Value);

    public static string Write(WallClockDateTime wallClock) => Text(wallClock.Value);

    // Also reads what earlier versions and other tools stored: fewer or more fraction digits, a 'T', an offset.
    public static DateTime Read(string text) =>
        UtcInstant.FromStored(
            DateTime.Parse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal
            )
        );

    private static string Text(DateTime value) =>
        value.ToString(Format, CultureInfo.InvariantCulture);
}
