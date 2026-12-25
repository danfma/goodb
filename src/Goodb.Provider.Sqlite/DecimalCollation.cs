using System.Buffers;
using System.Globalization;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The collation that compares the <c>TEXT</c> a <c>Decimal</c> is stored as by its numeric value, which the
/// generated SQL names on every <c>Decimal</c> column and comparison. A computed value may be larger than a
/// <see cref="decimal"/>, or have more digits, and is compared with all of them, as PostgreSQL compares its
/// <c>numeric</c>. Text that is not a number, written by another tool, sorts after every number, by its bytes.
/// </summary>
internal static class DecimalCollation
{
    private const string Name = "goodb_decimal";

    // Up to this length a plain number has no digit that a decimal would round away.
    private const int ExactInDecimal = 28;

    private static readonly SearchValues<byte> PlainNumber = SearchValues.Create("-.0123456789"u8);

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
        // The common case, which allocates nothing.
        if (TryReadShort(left, out var leftShort) && TryReadShort(right, out var rightShort))
        {
            return leftShort.CompareTo(rightShort);
        }

        var isLeftNumber = ExactDecimal.TryParse(left, out var leftNumber);
        var isRightNumber = ExactDecimal.TryParse(right, out var rightNumber);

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

    // Only digits, a sign and a point: what both readers take to be the same number.
    private static bool TryReadShort(ReadOnlySpan<byte> text, out decimal number)
    {
        number = 0;

        return text.Length <= ExactInDecimal
            && !text.ContainsAnyExcept(PlainNumber)
            && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }
}
