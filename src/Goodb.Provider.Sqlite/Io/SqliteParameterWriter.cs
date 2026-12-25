using System;
using System.Collections.Generic;
using System.Globalization;
using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Querying;
using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>
/// An <see cref="IParameterWriter"/> over a <see cref="SqliteParameterCollection"/>. Binds named
/// <c>@pN</c> parameters (matching <see cref="SqliteDialect"/>'s placeholders) so binding is order-independent.
/// Microsoft.Data.Sqlite maps Guid to TEXT and <c>byte[]</c> to BLOB; a date and time is formatted here
/// (<see cref="SqliteDateTimeText"/>). The value is boxed (an inherent cost of the SQLite parameter API, isolated to
/// this adapter — not the core hot path).
/// </summary>
internal sealed class SqliteParameterWriter(SqliteParameterCollection parameters) : IParameterWriter
{
    public void Write<T>(int index, T value) =>
        parameters.AddWithValue(
            "@p" + index.ToString(CultureInfo.InvariantCulture),
            value switch
            {
                DateTime instant => SqliteDateTimeText.Write(UtcInstant.From(instant)),
                WallClockDateTime wallClock => SqliteDateTimeText.Write(wallClock),
                TimeOnly time => ToMicrosecond(time),
                _ => (object?)value ?? DBNull.Value,
            }
        );

    // SQLite has no arrays: the list travels as one JSON text that 'json_each' reads.
    public void WriteList<T>(int index, IReadOnlyList<T> values) =>
        Write(index, SqliteListText.From(values));

    public void WriteArray<T>(int index, IReadOnlyCollection<T> values) =>
        Write(index, ValueCollectionJson.Array(values));

    // PostgreSQL and the literals of the constraints stop at the microsecond; a seventh digit would order the text
    // after the value it equals there.
    private static TimeOnly ToMicrosecond(TimeOnly time) =>
        new(time.Ticks - (time.Ticks % TimeSpan.TicksPerMicrosecond));
}
