using System.Globalization;
using System.Text.Json;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>Reads the current JSON token as a column value of type <typeparamref name="T"/>, without boxing it.</summary>
internal delegate T JsonColumnValueReader<T>(ref Utf8JsonReader reader);

/// <summary>Resolves the reader of <typeparamref name="T"/> once per type.</summary>
internal static class JsonColumnValue<T>
{
    public static readonly JsonColumnValueReader<T> Read = JsonColumnValues.ReaderOf<T>();
}

/// <summary>
/// Reads the storage classes SQLite puts in JSON the way <c>Microsoft.Data.Sqlite</c> reads them from a column:
/// decimals, dates, times and keys are TEXT, booleans are INTEGER. That is how Goodb writes them; a date that
/// something else stored as a Julian day or a Unix time is not read.
/// </summary>
internal static class JsonColumnValues
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly Dictionary<Type, Delegate> Readers = CreateReaders();

    public static JsonColumnValueReader<T> ReaderOf<T>() =>
        Readers.TryGetValue(typeof(T), out var reader)
            ? (JsonColumnValueReader<T>)reader
            : throw new NotSupportedException(
                $"A collection cannot hold values of type '{typeof(T)}'."
            );

    private static Dictionary<Type, Delegate> CreateReaders()
    {
        var readers = new Dictionary<Type, Delegate>
        {
            [typeof(string)] =
                (JsonColumnValueReader<string?>)(static (ref reader) => reader.GetString()),
        };

        Add(readers, static (ref reader) => reader.GetString()![0]);
        Add(readers, static (ref reader) => reader.GetByte());
        Add(readers, static (ref reader) => reader.GetInt16());
        Add(readers, static (ref reader) => reader.GetInt32());
        Add(readers, static (ref reader) => reader.GetInt64());
        Add(readers, static (ref reader) => (float)reader.GetDouble());
        Add(readers, static (ref reader) => reader.GetDouble());
        Add(readers, static (ref reader) => reader.GetInt64() != 0);
        Add(readers, static (ref reader) => reader.GetGuid());
        Add(readers, ReadDecimal);
        Add(readers, static (ref reader) => DateTime.Parse(reader.GetString()!, Invariant));
        Add(readers, static (ref reader) => DateOnly.Parse(reader.GetString()!, Invariant));
        Add(readers, static (ref reader) => TimeOnly.Parse(reader.GetString()!, Invariant));

        return readers;
    }

    private static void Add<T>(Dictionary<Type, Delegate> readers, JsonColumnValueReader<T> read)
        where T : struct
    {
        readers[typeof(T)] = read;

        readers[typeof(T?)] =
            (JsonColumnValueReader<T?>)(
                (ref reader) => reader.TokenType == JsonTokenType.Null ? null : read(ref reader)
            );
    }

    private static decimal ReadDecimal(ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.Number
            ? reader.GetDecimal()
            : decimal.Parse(reader.GetString()!, NumberStyles.Float, Invariant);
}
