using System;
using System.Collections.Generic;
using System.Globalization;
using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Querying;
using Goodb.StoredValues;
using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>
/// An <see cref="IParameterWriter"/> over a <see cref="SqliteParameterCollection"/>. Binds named
/// <c>@pN</c> parameters (matching <see cref="SqliteDialect"/>'s placeholders) so binding is order-independent.
/// Microsoft.Data.Sqlite maps Guid to TEXT and <c>byte[]</c> to BLOB; a date and time is formatted here
/// (<see cref="StoredText"/>). The value is boxed (an inherent cost of the SQLite parameter API, isolated to
/// this adapter — not the core hot path).
/// </summary>
internal sealed class SqliteParameterWriter(SqliteParameterCollection parameters) : IParameterWriter
{
    public void Write<T>(int index, T value) =>
        parameters.AddWithValue(
            "@p" + index.ToString(CultureInfo.InvariantCulture),
            value switch
            {
                DateTime instant => StoredText.Moment(UtcInstant.From(instant)),
                WallClockDateTime wallClock => StoredText.Moment(wallClock),
                TimeOnly time => StoredPrecision.TimeOfDay(time),
                _ => (object?)value ?? DBNull.Value,
            }
        );

    // SQLite has no arrays: the list travels as one JSON text that 'json_each' reads.
    public void WriteList<T>(int index, IReadOnlyList<T> values) =>
        Write(index, SqliteListText.From(values));

    public void WriteArray<T>(int index, IReadOnlyCollection<T> values) =>
        Write(index, ValueCollectionJson.Array(values));

    public void WriteMap<TKey, TValue>(int index, IReadOnlyDictionary<TKey, TValue> entries)
        where TKey : notnull => Write(index, ValueCollectionJson.Map(entries));

    public void WriteMapKey<TKey>(int index, TKey key)
        where TKey : notnull => Write(index, ValueCollectionJson.Key(key));

    public void WriteMapValue<TValue>(int index, TValue value) =>
        Write(index, ValueCollectionJson.Value(value));
}
