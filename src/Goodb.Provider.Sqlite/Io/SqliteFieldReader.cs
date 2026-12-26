using System.Runtime.CompilerServices;
using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Querying;
using Goodb.StoredValues;
using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>An <see cref="IFieldReader"/> over a <see cref="SqliteDataReader"/>. Typed reads dispatch to the
/// driver's <see cref="SqliteDataReader.GetFieldValue{T}(int)"/> (TEXT→Guid/DateTime affinity reads included).</summary>
internal sealed class SqliteFieldReader(SqliteDataReader reader) : IFieldReader
{
    public bool IsNull(int ordinal) => reader.IsDBNull(ordinal);

    public T GetValue<T>(int ordinal)
    {
        if (typeof(T) == typeof(DateTime))
        {
            var instant = ReadInstant(ordinal);

            return Unsafe.As<DateTime, T>(ref instant);
        }

        if (typeof(T) == typeof(DateTime?))
        {
            var instant = reader.IsDBNull(ordinal) ? default(DateTime?) : ReadInstant(ordinal);

            return Unsafe.As<DateTime?, T>(ref instant);
        }

        return reader.GetFieldValue<T>(ordinal);
    }

    public T[] GetArray<T>(int ordinal) =>
        ValueCollectionJson.ReadArray<T>(reader.GetString(ordinal));

    public Dictionary<TKey, TValue> GetMap<TKey, TValue>(int ordinal)
        where TKey : notnull =>
        ValueCollectionJson.ReadMap<TKey, TValue>(reader.GetString(ordinal));

    // SQLite hands over TEXT as its UTF-8 bytes, which is what the JSON reader works on.
    public ICollectionReader GetCollection(int ordinal) =>
        new SqliteCollectionReader(reader.GetFieldValue<byte[]>(ordinal));

    // Another tool may have stored a Julian day, which only the driver reads.
    private DateTime ReadInstant(int ordinal) =>
        reader.GetFieldType(ordinal) == typeof(string)
            ? StoredText.ReadMoment(reader.GetString(ordinal))
            : UtcInstant.FromStored(reader.GetDateTime(ordinal));
}
