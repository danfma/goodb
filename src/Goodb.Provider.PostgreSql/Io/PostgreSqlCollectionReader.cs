using System.Runtime.CompilerServices;
using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Querying;
using Goodb.StoredValues;
using Npgsql;

namespace Goodb.Provider.PostgreSql.Io;

/// <summary>Reads a collection that travels as one typed array per column, NULL when there are no elements.</summary>
internal sealed class PostgreSqlCollectionReader(NpgsqlDataReader reader, int firstOrdinal)
    : ICollectionReader
{
    private int _ordinal = firstOrdinal;

    public T[] ReadColumn<T>()
    {
        var ordinal = _ordinal++;
        var values = reader.IsDBNull(ordinal) ? [] : reader.GetFieldValue<T[]>(ordinal);
        InUtc(values);

        return values;
    }

    public T[] ReadArray<T>(string element) => ValueCollectionJson.ReadArray<T>(element);

    public Dictionary<TKey, TValue> ReadMap<TKey, TValue>(string element)
        where TKey : notnull => ValueCollectionJson.ReadMap<TKey, TValue>(element);

    // Npgsql hands the elements of a timestamptz array over as local times.
    internal static void InUtc<T>(T[] values)
    {
        if (typeof(T) == typeof(DateTime))
        {
            var instants = Unsafe.As<T[], DateTime[]>(ref values);

            for (var i = 0; i < instants.Length; i++)
            {
                instants[i] = UtcInstant.FromStored(instants[i]);
            }
        }
        else if (typeof(T) == typeof(DateTime?))
        {
            var instants = Unsafe.As<T[], DateTime?[]>(ref values);

            for (var i = 0; i < instants.Length; i++)
            {
                if (instants[i] is { } instant)
                {
                    instants[i] = UtcInstant.FromStored(instant);
                }
            }
        }
    }
}
