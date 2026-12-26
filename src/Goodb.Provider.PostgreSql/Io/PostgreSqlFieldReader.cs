using System.Runtime.CompilerServices;
using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Querying;
using Goodb.StoredValues;
using Npgsql;

namespace Goodb.Provider.PostgreSql.Io;

/// <summary>No-boxing <see cref="IFieldReader"/> over an <see cref="NpgsqlDataReader"/> (research §2).</summary>
internal sealed class PostgreSqlFieldReader(NpgsqlDataReader reader) : IFieldReader
{
    public bool IsNull(int ordinal) => reader.IsDBNull(ordinal);

    public T GetValue<T>(int ordinal)
    {
        if (typeof(T) == typeof(DateTime))
        {
            var instant = UtcInstant.FromStored(reader.GetFieldValue<DateTime>(ordinal)).Value;

            return Unsafe.As<DateTime, T>(ref instant);
        }

        if (typeof(T) == typeof(DateTime?))
        {
            var instant = reader.IsDBNull(ordinal)
                ? default(DateTime?)
                : UtcInstant.FromStored(reader.GetFieldValue<DateTime>(ordinal));

            return Unsafe.As<DateTime?, T>(ref instant);
        }

        return reader.GetFieldValue<T>(ordinal);
    }

    public T[] GetArray<T>(int ordinal)
    {
        // Npgsql reads an array of bytes as 'bytea', and the column is 'smallint[]'.
        if (typeof(T) == typeof(byte))
        {
            var bytes = Array.ConvertAll(
                reader.GetFieldValue<short[]>(ordinal),
                x => checked((byte)x)
            );

            return Unsafe.As<byte[], T[]>(ref bytes);
        }

        var values = reader.GetFieldValue<T[]>(ordinal);
        PostgreSqlCollectionReader.InUtc(values);

        return values;
    }

    public Dictionary<TKey, TValue> GetMap<TKey, TValue>(int ordinal)
        where TKey : notnull =>
        ValueCollectionJson.ReadMap<TKey, TValue>(reader.GetFieldValue<string>(ordinal));

    public ICollectionReader GetCollection(int ordinal) =>
        new PostgreSqlCollectionReader(reader, ordinal);
}
