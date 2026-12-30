using System.Buffers.Text;
using System.Globalization;
using System.Numerics;
using System.Text;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The functions <c>goodb_text_*</c>, which read a text as the value that it writes (092): NULL for a text that is not
/// written as Goodb writes the value, the same as the SQL of PostgreSQL says. None ever fails on what a text holds.
/// </summary>
internal static class TextValueFunctions
{
    // As many characters as a Double needs for all of its digits.
    private const int LongestReal = 1100;

    private const int DecimalMaxScale = 28;
    private const int UuidLength = 36;

    private static readonly UInt128 DecimalMaxDigits = (UInt128)decimal.MaxValue;

    private delegate void ValueWriter(sqlite3_context context, ReadOnlySpan<byte> text);

    public static void Register(SqliteConnection connection)
    {
        Define(connection, "goodb_text_byte", WriteWhole<byte>);
        Define(connection, "goodb_text_short", WriteWhole<short>);
        Define(connection, "goodb_text_int", WriteWhole<int>);
        Define(connection, "goodb_text_long", WriteWhole<long>);
        Define(connection, "goodb_text_float", WriteReal<float>);
        Define(connection, "goodb_text_double", WriteReal<double>);
        Define(connection, "goodb_text_decimal", WriteDecimal);
        Define(connection, "goodb_text_uuid", WriteUuid);
        Define(connection, "goodb_text_bool", WriteBool);
        Define(connection, "goodb_text_date", WriteDate);
    }

    private static void Define(SqliteConnection connection, string name, ValueWriter writer)
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            name,
            1,
            raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC,
            writer,
            static (context, state, values) => Evaluate(context, (ValueWriter)state, values[0])
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    // Native SQLite calls this, so an exception that leaves it ends the process.
    private static void Evaluate(sqlite3_context context, ValueWriter writer, sqlite3_value value)
    {
        try
        {
            if (raw.sqlite3_value_type(value) != raw.SQLITE_TEXT)
            {
                raw.sqlite3_result_null(context);

                return;
            }

            writer(context, raw.sqlite3_value_blob(value));
        }
        catch (Exception exception)
        {
            raw.sqlite3_result_error(context, exception.Message);
        }
    }

    private static void WriteWhole<T>(sqlite3_context context, ReadOnlySpan<byte> text)
        where T : struct, IBinaryInteger<T>
    {
        if (
            IsNumber(text, takesPoint: false)
            && T.TryParse(
                text,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out var whole
            )
        )
        {
            raw.sqlite3_result_int64(context, long.CreateChecked(whole));
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    private static void WriteReal<T>(sqlite3_context context, ReadOnlySpan<byte> text)
        where T : struct, IFloatingPointIeee754<T>
    {
        if (
            text.Length <= LongestReal
            && IsNumber(text, takesPoint: true)
            && T.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && T.IsFinite(number)
            && (number != T.Zero || IsZero(text))
        )
        {
            raw.sqlite3_result_double(context, double.CreateChecked(number));
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    // The text is what the column holds, with the zeros at its end, as a Decimal of C# has them.
    private static void WriteDecimal(sqlite3_context context, ReadOnlySpan<byte> text)
    {
        if (IsNumber(text, takesPoint: true) && IsHeldByDecimal(text))
        {
            raw.sqlite3_result_text(context, text);
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    // decimal.TryParse rounds a number with more digits than it holds, so they are counted here.
    private static bool IsHeldByDecimal(ReadOnlySpan<byte> number)
    {
        var digits = UInt128.Zero;
        var scale = 0;
        var isFraction = false;

        foreach (var character in number)
        {
            if (character == '-')
            {
                continue;
            }

            if (character == '.')
            {
                isFraction = true;

                continue;
            }

            digits = digits * 10 + (UInt128)(character - '0');
            scale += isFraction ? 1 : 0;

            if (digits > DecimalMaxDigits || scale > DecimalMaxScale)
            {
                return false;
            }
        }

        return true;
    }

    // The driver stores a Uuid in upper case.
    private static void WriteUuid(sqlite3_context context, ReadOnlySpan<byte> text)
    {
        if (
            text.Length == UuidLength
            && !text.ContainsAnyInRange((byte)'A', (byte)'F')
            && Utf8Parser.TryParse(text, out Guid _, out var read, 'D')
            && read == UuidLength
        )
        {
            raw.sqlite3_result_text(context, Encoding.UTF8.GetString(text).ToUpperInvariant());
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    private static void WriteBool(sqlite3_context context, ReadOnlySpan<byte> text)
    {
        if (text.SequenceEqual("true"u8))
        {
            raw.sqlite3_result_int64(context, 1);
        }
        else if (text.SequenceEqual("false"u8))
        {
            raw.sqlite3_result_int64(context, 0);
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    private static void WriteDate(sqlite3_context context, ReadOnlySpan<byte> text)
    {
        var written = text.Length == "yyyy-MM-dd".Length ? Encoding.UTF8.GetString(text) : null;

        if (
            DateOnly.TryParseExact(
                written,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out _
            )
        )
        {
            raw.sqlite3_result_text(context, written);
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    // '-' only before what is not zero, no zero in front of another digit, and digits on both sides of a point.
    private static bool IsNumber(ReadOnlySpan<byte> text, bool takesPoint)
    {
        var isNegative = text.StartsWith("-"u8);
        var unsigned = isNegative ? text[1..] : text;
        var point = takesPoint ? unsigned.IndexOf((byte)'.') : -1;
        var whole = point < 0 ? unsigned : unsigned[..point];

        return AreDigits(whole)
            && (whole.Length == 1 || whole[0] != '0')
            && (point < 0 || AreDigits(unsigned[(point + 1)..]))
            && !(isNegative && IsZero(unsigned));
    }

    private static bool AreDigits(ReadOnlySpan<byte> text) =>
        !text.IsEmpty && !text.ContainsAnyExceptInRange((byte)'0', (byte)'9');

    private static bool IsZero(ReadOnlySpan<byte> number) => !number.ContainsAnyExcept("0."u8);
}
