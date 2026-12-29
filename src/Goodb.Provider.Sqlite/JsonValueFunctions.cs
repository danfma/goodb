using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Deterministic functions registered on every SQLite connection to read a typed optional value along an object key
/// path inside a stored <c>Json</c> document (089), matching PostgreSQL <c>jsonb</c> semantics across all nine
/// supported types without ever failing on document contents.
/// </summary>
internal static class JsonValueFunctions
{
    private const int DecimalMaxScale = 28;
    private const int DecimalMaxDigits = 29;
    private const int LongMaxDigits = 19;

    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 1000 };

    public static void Register(SqliteConnection connection)
    {
        Define(connection, "goodb_json_string", TargetKind.String);
        Define(connection, "goodb_json_bool", TargetKind.Bool);
        Define(connection, "goodb_json_byte", TargetKind.Byte);
        Define(connection, "goodb_json_short", TargetKind.Short);
        Define(connection, "goodb_json_int", TargetKind.Int);
        Define(connection, "goodb_json_long", TargetKind.Long);
        Define(connection, "goodb_json_float", TargetKind.Float);
        Define(connection, "goodb_json_double", TargetKind.Double);
        Define(connection, "goodb_json_decimal", TargetKind.Decimal);
    }

    private static void Define(SqliteConnection connection, string name, TargetKind kind)
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            name,
            -1,
            raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC,
            kind,
            static (context, state, values) => Evaluate(context, (TargetKind)state, values)
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    private static void Evaluate(sqlite3_context context, TargetKind kind, sqlite3_value[] values)
    {
        if (values.Length < 2 || raw.sqlite3_value_type(values[0]) != raw.SQLITE_TEXT)
        {
            raw.sqlite3_result_null(context);

            return;
        }

        var keys = new string[values.Length - 1];

        for (var i = 1; i < values.Length; i++)
        {
            if (raw.sqlite3_value_type(values[i]) == raw.SQLITE_NULL)
            {
                raw.sqlite3_result_null(context);

                return;
            }

            keys[i - 1] = Encoding.UTF8.GetString(raw.sqlite3_value_blob(values[i]));
        }

        var bytes = raw.sqlite3_value_blob(values[0]);

        try
        {
            using var document = JsonDocument.Parse(bytes.ToArray(), DocumentOptions);
            var current = document.RootElement;

            for (var i = 0; i < keys.Length; i++)
            {
                if (
                    current.ValueKind != JsonValueKind.Object
                    || !current.TryGetProperty(keys[i], out current)
                )
                {
                    raw.sqlite3_result_null(context);

                    return;
                }
            }

            WriteResult(context, kind, current);
        }
        catch (JsonException)
        {
            raw.sqlite3_result_null(context);
        }
        catch (ArgumentException)
        {
            raw.sqlite3_result_null(context);
        }
    }

    private static void WriteResult(sqlite3_context context, TargetKind kind, JsonElement value)
    {
        switch (kind)
        {
            case TargetKind.String:
                if (value.ValueKind == JsonValueKind.String)
                {
                    raw.sqlite3_result_text(context, value.GetString()!);
                }
                else
                {
                    raw.sqlite3_result_null(context);
                }

                return;

            case TargetKind.Bool:
                if (value.ValueKind == JsonValueKind.True)
                {
                    raw.sqlite3_result_int64(context, 1);
                }
                else if (value.ValueKind == JsonValueKind.False)
                {
                    raw.sqlite3_result_int64(context, 0);
                }
                else
                {
                    raw.sqlite3_result_null(context);
                }

                return;
        }

        if (value.ValueKind != JsonValueKind.Number)
        {
            raw.sqlite3_result_null(context);

            return;
        }

        WriteNumber(context, kind, value.GetRawText());
    }

    private static void WriteNumber(sqlite3_context context, TargetKind kind, string rawNumber)
    {
        var parsed = ParsedNumber.Parse(rawNumber);

        switch (kind)
        {
            case TargetKind.Byte:
                WriteInteger(context, parsed, byte.MinValue, byte.MaxValue);
                break;
            case TargetKind.Short:
                WriteInteger(context, parsed, short.MinValue, short.MaxValue);
                break;
            case TargetKind.Int:
                WriteInteger(context, parsed, int.MinValue, int.MaxValue);
                break;
            case TargetKind.Long:
                WriteInteger(context, parsed, long.MinValue, long.MaxValue);
                break;
            case TargetKind.Float:
                WriteFloat(context, parsed, rawNumber);
                break;
            case TargetKind.Double:
                WriteDouble(context, parsed, rawNumber);
                break;
            case TargetKind.Decimal:
                WriteDecimal(context, parsed);
                break;
            default:
                raw.sqlite3_result_null(context);
                break;
        }
    }

    private static void WriteInteger(
        sqlite3_context context,
        ParsedNumber number,
        long min,
        long max
    )
    {
        if (number.TryToInt64(out var whole) && whole >= min && whole <= max)
        {
            raw.sqlite3_result_int64(context, whole);
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    private static void WriteFloat(sqlite3_context context, ParsedNumber number, string rawNumber)
    {
        if (number.IsZero)
        {
            raw.sqlite3_result_double(context, 0.0);

            return;
        }

        if (
            !number.ExponentOverflowed
            && float.TryParse(
                rawNumber,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var f
            )
            && float.IsFinite(f)
            && f != 0f
        )
        {
            raw.sqlite3_result_double(context, f);
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    private static void WriteDouble(sqlite3_context context, ParsedNumber number, string rawNumber)
    {
        if (number.IsZero)
        {
            raw.sqlite3_result_double(context, 0.0);

            return;
        }

        if (
            !number.ExponentOverflowed
            && double.TryParse(
                rawNumber,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var d
            )
            && double.IsFinite(d)
            && d != 0d
        )
        {
            raw.sqlite3_result_double(context, d);
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    private static void WriteDecimal(sqlite3_context context, ParsedNumber number)
    {
        if (number.TryToCanonicalDecimal(out var text))
        {
            raw.sqlite3_result_text(context, text);
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    private enum TargetKind
    {
        String,
        Bool,
        Byte,
        Short,
        Int,
        Long,
        Float,
        Double,
        Decimal,
    }

    // Exact decimal decomposition of a valid RFC 8259 JSON number into sign, trimmed significant digits, and base-10 exponent.
    private readonly record struct ParsedNumber(
        bool IsZero,
        bool IsNegative,
        bool ExponentOverflowed,
        string SignificantDigits,
        long Exponent10
    )
    {
        public static ParsedNumber Parse(string raw)
        {
            var span = raw.AsSpan();
            var isNegative = span[0] == '-';

            if (isNegative)
            {
                span = span[1..];
            }

            var expIndex = span.IndexOfAny('e', 'E');
            var mantissa = expIndex >= 0 ? span[..expIndex] : span;
            var rawExponent = 0L;
            var exponentOverflowed = false;

            if (expIndex >= 0)
            {
                var expSpan = span[(expIndex + 1)..];

                if (
                    !long.TryParse(
                        expSpan,
                        NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture,
                        out rawExponent
                    )
                )
                {
                    exponentOverflowed = true;
                }
            }

            var dotIndex = mantissa.IndexOf('.');
            var whole = dotIndex >= 0 ? mantissa[..dotIndex] : mantissa;
            var fraction = dotIndex >= 0 ? mantissa[(dotIndex + 1)..] : [];

            var digits = new char[whole.Length + fraction.Length];
            whole.CopyTo(digits);
            fraction.CopyTo(digits.AsSpan(whole.Length));

            var start = 0;

            while (start < digits.Length && digits[start] == '0')
            {
                start++;
            }

            if (start == digits.Length)
            {
                return new ParsedNumber(true, false, false, string.Empty, 0);
            }

            var end = digits.Length - 1;

            while (end > start && digits[end] == '0')
            {
                end--;
            }

            var trailingZeros = digits.Length - 1 - end;
            var significant = new string(digits, start, end - start + 1);

            if (exponentOverflowed)
            {
                return new ParsedNumber(false, isNegative, true, significant, 0);
            }

            try
            {
                var exp10 = checked(rawExponent - fraction.Length + trailingZeros);

                return new ParsedNumber(false, isNegative, false, significant, exp10);
            }
            catch (OverflowException)
            {
                return new ParsedNumber(false, isNegative, true, significant, 0);
            }
        }

        public bool TryToInt64(out long value)
        {
            value = 0;

            if (IsZero)
            {
                return true;
            }

            if (ExponentOverflowed || Exponent10 < 0)
            {
                return false;
            }

            if (Exponent10 > LongMaxDigits || SignificantDigits.Length + Exponent10 > LongMaxDigits)
            {
                return false;
            }

            var text = BuildIntegerText();

            return long.TryParse(
                text,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out value
            );
        }

        public bool TryToCanonicalDecimal(out string text)
        {
            text = "0";

            if (IsZero)
            {
                return true;
            }

            if (ExponentOverflowed)
            {
                return false;
            }

            var scale = Exponent10 < 0 ? -Exponent10 : 0L;

            if (scale > DecimalMaxScale)
            {
                return false;
            }

            var trailing = Exponent10 > 0 ? Exponent10 : 0L;

            if (
                trailing > DecimalMaxDigits
                || SignificantDigits.Length + trailing > DecimalMaxDigits
            )
            {
                return false;
            }

            var unscaled =
                trailing == 0
                    ? SignificantDigits
                    : SignificantDigits + new string('0', (int)trailing);

            if (
                !decimal.TryParse(
                    unscaled,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var magnitude
                )
            )
            {
                return false;
            }

            var bits = decimal.GetBits(magnitude);
            var constructed = new decimal(bits[0], bits[1], bits[2], IsNegative, (byte)scale);
            text = constructed.ToString(CultureInfo.InvariantCulture);

            return true;
        }

        private string BuildIntegerText()
        {
            var sign = IsNegative ? "-" : string.Empty;
            var zeros = Exponent10 == 0 ? string.Empty : new string('0', (int)Exponent10);

            return sign + SignificantDigits + zeros;
        }
    }
}
