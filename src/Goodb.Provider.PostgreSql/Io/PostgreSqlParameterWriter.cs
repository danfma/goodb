using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Querying;
using Goodb.StoredValues;
using Npgsql;
using NpgsqlTypes;

namespace Goodb.Provider.PostgreSql.Io;

/// <summary>
/// No-boxing <see cref="IParameterWriter"/> that puts generic <see cref="NpgsqlParameter{T}"/>
/// values (via <c>TypedValue</c>) in a command's collection. Npgsql binds positional placeholders (<c>$1</c>,
/// <c>$2</c>, …) by their place in it, so each value goes to the place of its number (#429).
/// </summary>
internal sealed class PostgreSqlParameterWriter(NpgsqlParameterCollection parameters)
    : IParameterWriter
{
    public void Write<T>(int index, T value) => Put(index, ParameterOf(value));

    public void WriteList<T>(int index, IReadOnlyList<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        AddArray(index, values);
    }

    public void WriteArray<T>(int index, IReadOnlyCollection<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        if (values is IReadOnlyCollection<string> texts && texts.Contains(null!))
        {
            throw new ArgumentException("A collection of values holds no null.", nameof(values));
        }

        AddArray(index, values);
    }

    public void WriteMap<TKey, TValue>(int index, IReadOnlyDictionary<TKey, TValue> entries)
        where TKey : notnull => Write(index, ValueCollectionJson.Map(entries));

    public void WriteMapKey<TKey>(int index, TKey key)
        where TKey : notnull => Write(index, ValueCollectionJson.Key(key));

    public void WriteMapValue<TValue>(int index, TValue value) =>
        Write(index, ValueCollectionJson.Value(value));

    // Generated code writes in order, so the first branch is its only one. A place that is never written keeps a parameter
    // without a value, which Npgsql refuses before it sends anything.
    private void Put(int index, NpgsqlParameter parameter)
    {
        if (index == parameters.Count + 1)
        {
            parameters.Add(parameter);

            return;
        }

        while (parameters.Count < index)
        {
            parameters.Add(new NpgsqlParameter());
        }

        parameters[index - 1] = parameter;
    }

    // A null among the values of a list equals no row; only a stored collection refuses it.
    private void AddArray<T>(int index, IReadOnlyCollection<T> values)
    {
        switch (values)
        {
            // Npgsql sends a byte[] as bytea, and the column of a Byte is a smallint.
            case IReadOnlyCollection<byte> bytes:
                Write(index, bytes.Select(x => (short)x).ToArray());
                break;
            case IReadOnlyCollection<char> characters:
                Write(index, characters.Select(x => x.ToString()).ToArray());
                break;
            // Npgsql types an array by its first item, and one that holds nothing says nothing: the instants are named.
            case IReadOnlyCollection<DateTime> instants:
                Put(
                    index,
                    new NpgsqlParameter<DateTime[]>
                    {
                        NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.TimestampTz,
                        TypedValue = [.. instants.Select(x => UtcInstant.From(x).Value)],
                    }
                );

                break;
            case IReadOnlyCollection<DateTime?> instants:
                Put(
                    index,
                    new NpgsqlParameter<DateTime?[]>
                    {
                        NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.TimestampTz,
                        TypedValue =
                        [
                            .. instants.Select(x =>
                                x is { } y ? UtcInstant.From(y).Value : (DateTime?)null
                            ),
                        ],
                    }
                );

                break;
            case IReadOnlyCollection<WallClockDateTime?> wallClocks:
                Put(
                    index,
                    new NpgsqlParameter<DateTime?[]>
                    {
                        NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Timestamp,
                        TypedValue = [.. wallClocks.Select(x => x?.Value)],
                    }
                );

                break;
            case IReadOnlyCollection<WallClockDateTime> wallClocks:
                Put(
                    index,
                    new NpgsqlParameter<DateTime[]>
                    {
                        NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Timestamp,
                        TypedValue = [.. wallClocks.Select(x => x.Value)],
                    }
                );

                break;
            default:
                Write(index, values.ToArray());
                break;
        }
    }

    // A UTC DateTime is sent as timestamptz; Npgsql would send any other kind as a time without a zone, which
    // is what a wall-clock time is. Npgsql does not know the wall-clock type, so an absent one is typed here.
    private static NpgsqlParameter ParameterOf<T>(T value) =>
        value switch
        {
            DateTime instant => new NpgsqlParameter<DateTime>
            {
                TypedValue = UtcInstant.From(instant),
            },
            WallClockDateTime wallClock => new NpgsqlParameter<DateTime>
            {
                NpgsqlDbType = NpgsqlDbType.Timestamp,
                TypedValue = wallClock,
            },
            null when typeof(T) == typeof(WallClockDateTime?) => new NpgsqlParameter<DateTime?>
            {
                NpgsqlDbType = NpgsqlDbType.Timestamp,
                TypedValue = null,
            },
            _ => new NpgsqlParameter<T> { TypedValue = value },
        };
}
