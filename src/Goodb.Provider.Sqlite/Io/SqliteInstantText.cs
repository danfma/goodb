using System.Globalization;
using Goodb.Abstractions.Mapping;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>
/// How an instant is stored in SQLite: UTC text of one fixed width, so that the order of the texts is the order of
/// the instants. <c>std::now()</c> is rendered to the same format.
/// </summary>
internal static class SqliteInstantText
{
    private const string Format = "yyyy-MM-dd HH:mm:ss.ffffff";

    public static string Write(UtcInstant instant) =>
        instant.Value.ToString(Format, CultureInfo.InvariantCulture);

    // Also reads what earlier versions and other tools stored: fewer or more fraction digits, a 'T', an offset.
    public static DateTime Read(string text) =>
        UtcInstant.FromStored(
            DateTime.Parse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal
            )
        );
}
