using System.Globalization;

namespace Goodb.Sqlite;

/// <summary>
/// The text of the values that a SQLite column holds in the form of Microsoft.Data.Sqlite, for what writes them without
/// binding them: a list of an <c>in</c>, and the data statements of a migration. One that differs finds no row.
/// </summary>
internal static class SqliteColumnText
{
    /// <summary>What SQLite, which has no name for infinity, reads as one.</summary>
    public const string Infinity = "9e999";

    /// <summary>
    /// A decimal, which has at least one place. One in a collection keeps the zeros that it has, and neither may take the
    /// form of the other.
    /// </summary>
    public static string Decimal(decimal number) =>
        number.ToString("0.0###########################", CultureInfo.InvariantCulture);
}
