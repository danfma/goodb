using System.Text.Json;
using Goodb.Abstractions.Querying;
using Goodb.StoredValues;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>
/// Reads a collection that travels as a JSON array with one inner array per column:
/// <c>[["a","b"],[1,2]]</c>.
/// </summary>
internal sealed class SqliteCollectionReader(byte[] json) : ICollectionReader
{
    private JsonReaderState _state;
    private int _position;

    public T[] ReadColumn<T>()
    {
        var reader = new Utf8JsonReader(json.AsSpan(_position), isFinalBlock: false, _state);
        MoveToColumn(ref reader);

        var readValue = JsonColumnValue<T>.Read;
        var values = new List<T>();

        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            values.Add(readValue(ref reader));
        }

        _position += (int)reader.BytesConsumed;
        _state = reader.CurrentState;

        return [.. values];
    }

    // A collection inside a collection travels as a JSON text of its own.
    public T[]?[] ReadArrayColumn<T>() =>
        Array.ConvertAll(
            ReadColumn<string?>(),
            static x => x is null ? null : ValueCollectionJson.ReadArray<T>(x)
        );

    public Dictionary<TKey, TValue>?[] ReadMapColumn<TKey, TValue>()
        where TKey : notnull =>
        Array.ConvertAll(
            ReadColumn<string?>(),
            static x => x is null ? null : ValueCollectionJson.ReadMap<TKey, TValue>(x)
        );

    private void MoveToColumn(ref Utf8JsonReader reader)
    {
        if (_position == 0)
        {
            reader.Read();
        }

        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
        {
            throw new InvalidOperationException("The collection has no more columns.");
        }
    }
}
