using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Goodb.Abstractions.Mapping;

/// <summary>
/// The JSON of a collection of values (037), the one form that is stored and read: the column of a collection on SQLite,
/// the <c>jsonb</c> of a <c>Map</c> on PostgreSQL, and each element that a collection inside a collection travels as.
/// </summary>
/// <remarks>
/// A <c>Decimal</c> is a text, which keeps its trailing zeros. A <c>Bool</c> is 1 or 0. A date and time is a text of one
/// width in UTC, a <c>Uuid</c> a text in upper case: the forms that a column of one value has on SQLite. Every type
/// is told by <c>typeof</c>, which the compiler resolves for each instantiation, so nothing is boxed or reflected on.
/// </remarks>
public static class ValueCollectionJson
{
    private const string MomentFormat = "yyyy-MM-dd HH:mm:ss.ffffff";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // The JSON writer would put U+FFFD where a text is not one, which would lose it without a word.
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    /// <summary>The JSON array of <paramref name="values"/>, in their order.</summary>
    public static string Array<T>(IReadOnlyCollection<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        var buffer = new ArrayBufferWriter<byte>();

        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();

            foreach (var value in values)
            {
                Write(json, value);
            }

            json.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>The JSON object of <paramref name="entries"/>.</summary>
    /// <exception cref="ArgumentException">Two keys are one at the precision they are stored with.</exception>
    public static string Map<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> entries)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(entries);

        var buffer = new ArrayBufferWriter<byte>();
        var written = new HashSet<string>(entries.Count, StringComparer.Ordinal);

        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();

            foreach (var (key, value) in entries)
            {
                var name = Key(key);

                if (!written.Add(name))
                {
                    throw new ArgumentException(
                        $"Two keys of the map are stored as '{name}'.",
                        nameof(entries)
                    );
                }

                json.WritePropertyName(name);
                Write(json, value);
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>The JSON of one value.</summary>
    public static string Value<T>(T value)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var json = new Utf8JsonWriter(buffer))
        {
            Write(json, value);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>The name that a key of a <c>Map</c> has.</summary>
    public static string Key<T>(T key)
    {
        if (typeof(T) == typeof(string))
        {
            return Whole(Unsafe.As<T, string>(ref key));
        }

        if (typeof(T) == typeof(char))
        {
            return Whole(Unsafe.As<T, char>(ref key).ToString());
        }

        var text = Value(key);

        // A value that is a JSON text is its content, which holds nothing to escape for any of these types; a number
        // is its digits.
        return text.Trim('"');
    }

    /// <summary>The values of a JSON array, in its order.</summary>
    public static T[] ReadArray<T>(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
        var values = new List<T>();
        Expect(ref reader, JsonTokenType.StartArray);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            values.Add(Read<T>(ref reader));
        }

        return [.. values];
    }

    /// <summary>The entries of a JSON object.</summary>
    public static Dictionary<TKey, TValue> ReadMap<TKey, TValue>(string json)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(json);

        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
        var entries = new Dictionary<TKey, TValue>();
        Expect(ref reader, JsonTokenType.StartObject);

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var key = ReadKey<TKey>(reader.GetString()!);
            reader.Read();

            // 'Add' throws on a key that is there already, so that no entry is lost without a word.
            entries.Add(key, Read<TValue>(ref reader));
        }

        return entries;
    }

    private static void Expect(ref Utf8JsonReader reader, JsonTokenType start)
    {
        if (!reader.Read() || reader.TokenType != start)
        {
            throw new InvalidOperationException(
                $"The stored collection is not a JSON {(start == JsonTokenType.StartArray ? "array" : "object")}."
            );
        }
    }

    private static void Write<T>(Utf8JsonWriter json, T value)
    {
        if (typeof(T) == typeof(string))
        {
            var text =
                Unsafe.As<T, string>(ref value)
                ?? throw new ArgumentException("A collection of values holds no null.");

            json.WriteStringValue(Whole(text));
        }
        else if (typeof(T) == typeof(char))
        {
            json.WriteStringValue(Whole(Unsafe.As<T, char>(ref value).ToString()));
        }
        else if (typeof(T) == typeof(bool))
        {
            json.WriteNumberValue(Unsafe.As<T, bool>(ref value) ? 1 : 0);
        }
        else if (typeof(T) == typeof(byte))
        {
            json.WriteNumberValue(Unsafe.As<T, byte>(ref value));
        }
        else if (typeof(T) == typeof(short))
        {
            json.WriteNumberValue(Unsafe.As<T, short>(ref value));
        }
        else if (typeof(T) == typeof(int))
        {
            json.WriteNumberValue(Unsafe.As<T, int>(ref value));
        }
        else if (typeof(T) == typeof(long))
        {
            json.WriteNumberValue(Unsafe.As<T, long>(ref value));
        }
        else if (typeof(T) == typeof(decimal))
        {
            json.WriteStringValue(Unsafe.As<T, decimal>(ref value).ToString(Invariant));
        }
        else if (typeof(T) == typeof(Guid))
        {
            json.WriteStringValue(Unsafe.As<T, Guid>(ref value).ToString().ToUpperInvariant());
        }
        else if (typeof(T) == typeof(DateTime))
        {
            var instant = UtcInstant.From(Unsafe.As<T, DateTime>(ref value)).Value;
            json.WriteStringValue(instant.ToString(MomentFormat, Invariant));
        }
        else if (typeof(T) == typeof(WallClockDateTime))
        {
            var moment = Unsafe.As<T, WallClockDateTime>(ref value).Value;
            json.WriteStringValue(moment.ToString(MomentFormat, Invariant));
        }
        else if (typeof(T) == typeof(DateOnly))
        {
            var day = Unsafe.As<T, DateOnly>(ref value);
            json.WriteStringValue(day.ToString(@"yyyy\-MM\-dd", Invariant));
        }
        else if (typeof(T) == typeof(TimeOnly))
        {
            var time = Unsafe.As<T, TimeOnly>(ref value);

            // To the microsecond, as the column of one value on either database.
            var format =
                time.Ticks % TimeSpan.TicksPerSecond < TimeSpan.TicksPerMicrosecond
                    ? "HH:mm:ss"
                    : "HH:mm:ss.ffffff0";

            json.WriteStringValue(time.ToString(format, Invariant));
        }
        else
        {
            throw new NotSupportedException(
                $"A collection cannot hold values of type '{typeof(T)}'."
            );
        }
    }

    // Throws an ArgumentException on half of a surrogate pair.
    private static string Whole(string text)
    {
        _ = Strict.GetByteCount(text);

        return text;
    }

    private static T Read<T>(ref Utf8JsonReader reader)
    {
        if (typeof(T) == typeof(string))
        {
            return As<string, T>(reader.GetString()!);
        }

        if (typeof(T) == typeof(char))
        {
            return As<char, T>(reader.GetString()![0]);
        }

        if (typeof(T) == typeof(bool))
        {
            // PostgreSQL writes 'true' where it makes the JSON of an array itself.
            var flag =
                reader.TokenType == JsonTokenType.Number
                    ? reader.GetInt32() != 0
                    : reader.GetBoolean();

            return As<bool, T>(flag);
        }

        if (typeof(T) == typeof(byte))
        {
            return As<byte, T>(reader.GetByte());
        }

        if (typeof(T) == typeof(short))
        {
            return As<short, T>(reader.GetInt16());
        }

        if (typeof(T) == typeof(int))
        {
            return As<int, T>(reader.GetInt32());
        }

        if (typeof(T) == typeof(long))
        {
            return As<long, T>(reader.GetInt64());
        }

        if (typeof(T) == typeof(decimal))
        {
            var number =
                reader.TokenType == JsonTokenType.Number
                    ? reader.GetDecimal()
                    : decimal.Parse(reader.GetString()!, NumberStyles.Float, Invariant);

            return As<decimal, T>(number);
        }

        return ReadText<T>(reader.GetString()!);
    }

    private static T ReadKey<T>(string name)
    {
        if (typeof(T) == typeof(string))
        {
            return As<string, T>(name);
        }

        if (typeof(T) == typeof(char))
        {
            return As<char, T>(name[0]);
        }

        if (typeof(T) == typeof(bool))
        {
            return As<bool, T>(name is "1" or "true");
        }

        if (typeof(T) == typeof(byte))
        {
            return As<byte, T>(byte.Parse(name, Invariant));
        }

        if (typeof(T) == typeof(short))
        {
            return As<short, T>(short.Parse(name, Invariant));
        }

        if (typeof(T) == typeof(int))
        {
            return As<int, T>(int.Parse(name, Invariant));
        }

        if (typeof(T) == typeof(long))
        {
            return As<long, T>(long.Parse(name, Invariant));
        }

        return ReadText<T>(name);
    }

    // The types whose JSON is a text in every place.
    private static T ReadText<T>(string text)
    {
        if (typeof(T) == typeof(Guid))
        {
            return As<Guid, T>(Guid.Parse(text));
        }

        if (typeof(T) == typeof(DateTime))
        {
            return As<DateTime, T>(Moment(text));
        }

        if (typeof(T) == typeof(WallClockDateTime))
        {
            return As<WallClockDateTime, T>(WallClockDateTime.FromStored(Moment(text)));
        }

        if (typeof(T) == typeof(DateOnly))
        {
            var day = text switch
            {
                "infinity" => DateOnly.MaxValue,
                "-infinity" => DateOnly.MinValue,
                _ => DateOnly.Parse(text, Invariant),
            };

            return As<DateOnly, T>(day);
        }

        if (typeof(T) == typeof(TimeOnly))
        {
            return As<TimeOnly, T>(TimeOnly.Parse(text, Invariant));
        }

        throw new NotSupportedException($"A collection cannot hold values of type '{typeof(T)}'.");
    }

    // A text without an offset is in UTC; PostgreSQL writes its infinities as words.
    private static DateTime Moment(string text) =>
        text switch
        {
            "infinity" => DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc),
            "-infinity" => DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
            _ => UtcInstant.FromStored(
                DateTime.Parse(
                    text,
                    Invariant,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal
                )
            ),
        };

    private static TTo As<TFrom, TTo>(TFrom value) => Unsafe.As<TFrom, TTo>(ref value);
}
