using System.Globalization;
using System.Numerics;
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
    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 1000 };

    public static void Register(SqliteConnection connection)
    {
        Define(connection, "goodb_json_string", WriteString);
        Define(connection, "goodb_json_bool", WriteBool);
        Define(connection, "goodb_json_byte", WriteByte);
        Define(connection, "goodb_json_short", WriteShort);
        Define(connection, "goodb_json_int", WriteInt);
        Define(connection, "goodb_json_long", WriteLong);
        Define(connection, "goodb_json_float", WriteFloat);
        Define(connection, "goodb_json_double", WriteDouble);
        Define(connection, "goodb_json_decimal", WriteDecimal);
    }

    private static void Define(
        SqliteConnection connection,
        string name,
        Action<sqlite3_context, JsonElement> writer
    )
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            name,
            -1,
            raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC,
            writer,
            static (context, state, values) =>
                Evaluate(context, (Action<sqlite3_context, JsonElement>)state, values)
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    // Native SQLite calls this, so an exception that leaves it ends the process.
    private static void Evaluate(
        sqlite3_context context,
        Action<sqlite3_context, JsonElement> writer,
        sqlite3_value[] values
    )
    {
        try
        {
            ReadValue(context, writer, values);
        }
        catch (JsonException)
        {
            raw.sqlite3_result_null(context);
        }
        catch (Exception exception)
        {
            raw.sqlite3_result_error(context, exception.Message);
        }
    }

    private static void ReadValue(
        sqlite3_context context,
        Action<sqlite3_context, JsonElement> writer,
        sqlite3_value[] values
    )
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

        using var document = JsonDocument.Parse(bytes.ToArray(), DocumentOptions);
        var current = document.RootElement;

        foreach (var key in keys)
        {
            if (!TryGetMember(current, key, out current))
            {
                raw.sqlite3_result_null(context);

                return;
            }
        }

        writer(context, current);
    }

    // Not TryGetProperty, which fails on a name that is no text, wherever it is in the object. The last one wins.
    private static bool TryGetMember(JsonElement element, string key, out JsonElement member)
    {
        member = default;

        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var found = false;

        foreach (var property in element.EnumerateObject())
        {
            if (IsNamed(property, key))
            {
                member = property.Value;
                found = true;
            }
        }

        return found;
    }

    private static bool IsNamed(JsonProperty property, string key)
    {
        try
        {
            return property.NameEquals(key);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void WriteString(sqlite3_context context, JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.String ? ReadText(value) : null;

        if (text is null)
        {
            raw.sqlite3_result_null(context);
        }
        else if (text.Length == 0)
        {
            // A span of no bytes has no address, which SQLite reads as NULL.
            raw.sqlite3_result_text(context, text);
        }
        else
        {
            // With the length, so that a character zero does not end the text.
            raw.sqlite3_result_text(context, Encoding.UTF8.GetBytes(text));
        }
    }

    // A lone surrogate, or bytes that are not UTF-8, are no text that C# holds.
    private static string? ReadText(JsonElement value)
    {
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static void WriteBool(sqlite3_context context, JsonElement value)
    {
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
    }

    private static void WriteByte(sqlite3_context context, JsonElement value) =>
        WriteInteger(context, value, byte.MinValue, byte.MaxValue);

    private static void WriteShort(sqlite3_context context, JsonElement value) =>
        WriteInteger(context, value, short.MinValue, short.MaxValue);

    private static void WriteInt(sqlite3_context context, JsonElement value) =>
        WriteInteger(context, value, int.MinValue, int.MaxValue);

    private static void WriteLong(sqlite3_context context, JsonElement value) =>
        WriteInteger(context, value, long.MinValue, long.MaxValue);

    private static void WriteInteger(sqlite3_context context, JsonElement value, long min, long max)
    {
        if (value.ValueKind != JsonValueKind.Number)
        {
            raw.sqlite3_result_null(context);

            return;
        }

        var number = JsonNumber.Parse(value.GetRawText());

        if (number.TryToInt64(out var whole) && whole >= min && whole <= max)
        {
            raw.sqlite3_result_int64(context, whole);
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    private static void WriteFloat(sqlite3_context context, JsonElement value) =>
        WriteReal<float>(context, value);

    private static void WriteDouble(sqlite3_context context, JsonElement value) =>
        WriteReal<double>(context, value);

    private static void WriteReal<T>(sqlite3_context context, JsonElement value)
        where T : IFloatingPointIeee754<T>
    {
        if (value.ValueKind != JsonValueKind.Number)
        {
            raw.sqlite3_result_null(context);

            return;
        }

        var rawNumber = value.GetRawText();
        var number = JsonNumber.Parse(rawNumber);

        if (number.IsZero)
        {
            raw.sqlite3_result_double(context, 0.0);

            return;
        }

        if (
            !number.ExponentOverflowed
            && T.TryParse(
                rawNumber,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var parsed
            )
            && T.IsFinite(parsed)
            && parsed != T.Zero
        )
        {
            raw.sqlite3_result_double(context, double.CreateChecked(parsed));
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }

    private static void WriteDecimal(sqlite3_context context, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number)
        {
            raw.sqlite3_result_null(context);

            return;
        }

        var number = JsonNumber.Parse(value.GetRawText());

        if (number.TryToCanonicalDecimal(out var text))
        {
            raw.sqlite3_result_text(context, text);
        }
        else
        {
            raw.sqlite3_result_null(context);
        }
    }
}
