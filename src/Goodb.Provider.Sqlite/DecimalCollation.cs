using System.Globalization;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The collation that compares the <c>TEXT</c> a <c>Decimal</c> is stored as by its numeric value, which the
/// generated SQL names on every <c>Decimal</c> column and comparison. Text that no <see cref="decimal"/> holds,
/// written by another tool, sorts after every number, by its bytes.
/// </summary>
internal static class DecimalCollation
{
    private const string Name = "goodb_decimal";

    // Registered below SqliteConnection.CreateCollation, which allocates two strings for every comparison.
    public static void Register(SqliteConnection connection)
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3__create_collation_utf8(
            handle,
            Name,
            null,
            static (_, left, right) => Compare(left, right)
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    // SQLite calls this from native code, so it must order any bytes and never throw.
    private static int Compare(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        var isLeftNumber = TryRead(left, out var leftNumber);
        var isRightNumber = TryRead(right, out var rightNumber);

        if (isLeftNumber && isRightNumber)
        {
            return leftNumber.CompareTo(rightNumber);
        }

        if (isLeftNumber != isRightNumber)
        {
            return isLeftNumber ? -1 : 1;
        }

        return left.SequenceCompareTo(right);
    }

    private static bool TryRead(ReadOnlySpan<byte> text, out decimal number) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
}
