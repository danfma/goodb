using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// The functions that the generated SQL calls on a collection of values (037), which SQLite stores as JSON text and has
/// no operator for. Each is one expression over the stored column, so a statement stays one statement. A NULL
/// collection, that of a row that is not there, gives NULL.
/// </summary>
/// <remarks>
/// The <c>_decimal</c> functions take two decimals for one value however many zeros they are written with, as C# and a
/// <c>numeric</c> of PostgreSQL do.
/// </remarks>
internal static class ValueCollectionFunctions
{
    public static void Register(SqliteConnection connection)
    {
        foreach (var (suffix, isDecimal) in new[] { ("", false), ("_decimal", true) })
        {
            Define(connection, "goodb_union" + suffix, 2, x => Union(x[0], x[1], isDecimal));
            Define(connection, "goodb_except" + suffix, 2, x => Except(x[0], x[1], isDecimal));
            Define(connection, "goodb_contains" + suffix, 2, x => Contains(x[0], x[1], isDecimal));
        }

        Define(connection, "goodb_concat", 2, x => Concat(x[0], x[1]));
        Define(connection, "goodb_map_put", 3, x => Put(x[0], x[1], x[2]));
        Define(connection, "goodb_map_remove", 2, x => Remove(x[0], x[1]));
        Define(connection, "goodb_map_contains", 2, x => HasKey(x[0], x[1]));
        Define(connection, "goodb_map_count", 1, x => Count(x[0]));
        Define(connection, "goodb_map_get", 2, x => Get(x[0], x[1]));
    }

    private static void Define(
        SqliteConnection connection,
        string name,
        int arguments,
        Func<string[], object?> function
    )
    {
        var handle = connection.Handle!;

        var result = raw.sqlite3_create_function(
            handle,
            name,
            arguments,
            raw.SQLITE_UTF8 | raw.SQLITE_DETERMINISTIC,
            function,
            static (context, state, values) => Run(context, (Func<string[], object?>)state, values)
        );

        SqliteException.ThrowExceptionForRC(result, handle);
    }

    private static void Run(
        sqlite3_context context,
        Func<string[], object?> function,
        sqlite3_value[] values
    )
    {
        var texts = new string[values.Length];

        for (var i = 0; i < values.Length; i++)
        {
            if (raw.sqlite3_value_type(values[i]) == raw.SQLITE_NULL)
            {
                raw.sqlite3_result_null(context);

                return;
            }

            // As bytes, which do not stop at a character zero.
            texts[i] = Encoding.UTF8.GetString(raw.sqlite3_value_blob(values[i]));
        }

        try
        {
            switch (function(texts))
            {
                case string text when text.Length == 0:
                    // A span of no bytes has no address, which SQLite reads as NULL.
                    raw.sqlite3_result_text(context, text);
                    break;
                case string text:
                    // With the length, so that a character zero does not end the text.
                    raw.sqlite3_result_text(context, Encoding.UTF8.GetBytes(text));
                    break;
                case long number:
                    raw.sqlite3_result_int64(context, number);
                    break;
                case double real:
                    raw.sqlite3_result_double(context, real);
                    break;
                // A function that gives nothing gives NULL.
                case null:
                    raw.sqlite3_result_null(context);
                    break;
            }
        }
        catch (Exception exception)
        {
            raw.sqlite3_result_error(context, exception.Message);
        }
    }

    // What a Set holds, then what it did not, each once.
    private static string Union(string collection, string added, bool isDecimal)
    {
        using var stored = JsonDocument.Parse(collection);
        using var given = JsonDocument.Parse(added);
        var held = Identities(stored.RootElement, isDecimal);
        var items = stored.RootElement.EnumerateArray().ToList();

        items.AddRange(
            given.RootElement.EnumerateArray().Where(x => held.Add(IdentityOf(x, isDecimal)))
        );

        return ArrayOf(items);
    }

    private static string Concat(string collection, string added)
    {
        using var stored = JsonDocument.Parse(collection);
        using var given = JsonDocument.Parse(added);

        return ArrayOf([
            .. stored.RootElement.EnumerateArray(),
            .. given.RootElement.EnumerateArray(),
        ]);
    }

    private static string Except(string collection, string removed, bool isDecimal)
    {
        using var stored = JsonDocument.Parse(collection);
        using var given = JsonDocument.Parse(removed);
        var gone = Identities(given.RootElement, isDecimal);

        return ArrayOf([
            .. stored
                .RootElement.EnumerateArray()
                .Where(x => !gone.Contains(IdentityOf(x, isDecimal))),
        ]);
    }

    // The value sought is one of SQL, whose text is what an item of the same type is written with.
    private static long Contains(string collection, string sought, bool isDecimal)
    {
        using var stored = JsonDocument.Parse(collection);
        var wanted = isDecimal ? Normalized(sought) : sought;

        return stored
            .RootElement.EnumerateArray()
            .Any(x => string.Equals(IdentityOf(x, isDecimal), wanted, StringComparison.Ordinal))
            ? 1L
            : 0L;
    }

    private static string Put(string map, string key, string value) =>
        Entries(
            map,
            (json, stored) =>
            {
                var isPut = false;

                foreach (var entry in stored.EnumerateObject())
                {
                    json.WritePropertyName(entry.Name);

                    if (string.Equals(entry.Name, key, StringComparison.Ordinal))
                    {
                        json.WriteRawValue(value);
                        isPut = true;
                    }
                    else
                    {
                        entry.Value.WriteTo(json);
                    }
                }

                if (!isPut)
                {
                    json.WritePropertyName(key);
                    json.WriteRawValue(value);
                }
            }
        );

    private static string Remove(string map, string key) =>
        Entries(
            map,
            (json, stored) =>
            {
                foreach (var entry in stored.EnumerateObject().Where(x => !x.NameEquals(key)))
                {
                    entry.WriteTo(json);
                }
            }
        );

    private static long HasKey(string map, string key)
    {
        using var stored = JsonDocument.Parse(map);

        return stored.RootElement.TryGetProperty(key, out _) ? 1L : 0L;
    }

    // The value of a key: a text as it is, a number as one, and nothing for a key that the map does not have.
    private static object? Get(string map, string key)
    {
        using var stored = JsonDocument.Parse(map);

        if (!stored.RootElement.TryGetProperty(key, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return value.TryGetInt64(out var whole) ? whole : (object)value.GetDouble();
    }

    private static long Count(string map)
    {
        using var stored = JsonDocument.Parse(map);

        return (long)stored.RootElement.EnumerateObject().Count();
    }

    private static HashSet<string> Identities(JsonElement array, bool isDecimal) =>
        array
            .EnumerateArray()
            .Select(x => IdentityOf(x, isDecimal))
            .ToHashSet(StringComparer.Ordinal);

    // What makes two items one: the text of a string whatever it escapes, and the digits of a number.
    private static string IdentityOf(JsonElement item, bool isDecimal)
    {
        if (isDecimal)
        {
            return Normalized(item.GetString()!);
        }

        return item.ValueKind == JsonValueKind.String ? item.GetString()! : item.GetRawText();
    }

    private static string Normalized(string number) =>
        decimal.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture)
            .ToString("G29", CultureInfo.InvariantCulture);

    private static string ArrayOf(IReadOnlyList<JsonElement> items) =>
        Written(json =>
        {
            json.WriteStartArray();

            foreach (var item in items)
            {
                item.WriteTo(json);
            }

            json.WriteEndArray();
        });

    private static string Entries(string map, Action<Utf8JsonWriter, JsonElement> write)
    {
        using var stored = JsonDocument.Parse(map);

        return Written(json =>
        {
            json.WriteStartObject();
            write(json, stored.RootElement);
            json.WriteEndObject();
        });
    }

    private static string Written(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var json = new Utf8JsonWriter(buffer))
        {
            write(json);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
