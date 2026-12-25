using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Goodb.Abstractions.Mapping;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>
/// A list as the JSON text <c>json_each</c> reads. Every value has the form Microsoft.Data.Sqlite gives it when it is
/// bound alone, so that it matches what was stored.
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
        var invariant = CultureInfo.InvariantCulture;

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
                json.WriteStringValue(number.ToString("0.0###########################", invariant));
                break;
            case Guid id:
                json.WriteStringValue(id.ToString().ToUpperInvariant());
                break;
            case DateTime moment:
                json.WriteStringValue(SqliteDateTimeText.Write(UtcInstant.From(moment)));

                break;
            case WallClockDateTime wallClock:
                json.WriteStringValue(SqliteDateTimeText.Write(wallClock));

                break;
            case DateOnly day:
                json.WriteStringValue(day.ToString(@"yyyy\-MM\-dd", invariant));
                break;
            case TimeOnly time:
                var format =
                    time.Ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fffffff";

                json.WriteStringValue(time.ToString(format, invariant));
                break;
            default:
                throw new NotSupportedException(
                    $"Goodb: a list of {typeof(T)} cannot be sent to SQLite."
                );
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
            json.WriteRawValue(number > 0 ? "9e999" : "-9e999", skipInputValidation: true);
        }
    }
}
