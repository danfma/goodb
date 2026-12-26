using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Goodb.Abstractions.Mapping;
using Goodb.Sqlite;
using Goodb.StoredValues;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>
/// A list as the JSON text <c>json_each</c> reads. Every value has the form Microsoft.Data.Sqlite gives it when it is
/// bound alone, so that it matches what was stored; bytes, which JSON does not hold, are their hexadecimal text.
/// </summary>
internal static class SqliteListText
{
    public static string From<T>(IReadOnlyList<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var buffer = new ArrayBufferWriter<byte>();

        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();

            for (var i = 0; i < values.Count; i++)
            {
                Write(json, values[i]);
            }

            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Write<T>(Utf8JsonWriter json, T value)
    {
        switch (value)
        {
            case null:
                json.WriteNullValue();
                break;
            case string text:
                json.WriteStringValue(text);
                break;
            case char character:
                json.WriteStringValue(character.ToString());
                break;
            case bool flag:
                json.WriteNumberValue(flag ? 1 : 0);
                break;
            case byte number:
                json.WriteNumberValue(number);
                break;
            case short number:
                json.WriteNumberValue(number);
                break;
            case int number:
                json.WriteNumberValue(number);
                break;
            case long number:
                json.WriteNumberValue(number);
                break;
            case float number:
                WriteReal(json, number);
                break;
            case double number:
                WriteReal(json, number);
                break;
            case decimal number:
                json.WriteStringValue(SqliteColumnText.Decimal(number));
                break;
            case byte[] bytes:
                WriteHex(json, bytes);
                break;
            case Guid id:
                json.WriteStringValue(StoredText.Uuid(id));
                break;
            case DateTime moment:
                json.WriteStringValue(StoredText.Moment(UtcInstant.From(moment)));

                break;
            case WallClockDateTime wallClock:
                json.WriteStringValue(StoredText.Moment(wallClock));

                break;
            case DateOnly day:
                json.WriteStringValue(StoredText.Day(day));
                break;
            case TimeOnly time:
                json.WriteStringValue(StoredText.Time(time));
                break;
            default:
                throw new NotSupportedException(
                    $"Goodb: a list of {typeof(T)} cannot be sent to SQLite."
                );
        }
    }

    // Read back with 'unhex'. The digits are written as UTF-8 into a rented buffer, without a text of them in between.
    private static void WriteHex(Utf8JsonWriter json, byte[] bytes)
    {
        var digits = ArrayPool<byte>.Shared.Rent(checked(bytes.Length * 2));

        try
        {
            if (!Convert.TryToHexString(bytes, digits, out var written))
            {
                throw new InvalidOperationException("Goodb: no room for the hexadecimal digits.");
            }

            json.WriteStringValue(digits.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(digits);
        }
    }

    // JSON has no infinity; SQLite reads an overflowing literal as one. It stores a NaN as NULL.
    private static void WriteReal(Utf8JsonWriter json, double number)
    {
        if (double.IsFinite(number))
        {
            json.WriteNumberValue(number);
        }
        else if (double.IsNaN(number))
        {
            json.WriteNullValue();
        }
        else
        {
            json.WriteRawValue(
                number > 0 ? SqliteColumnText.Infinity : "-" + SqliteColumnText.Infinity,
                skipInputValidation: true
            );
        }
    }
}
