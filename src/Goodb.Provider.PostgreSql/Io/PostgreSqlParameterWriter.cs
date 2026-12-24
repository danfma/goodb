using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Querying;
using Npgsql;
using NpgsqlTypes;

namespace Goodb.Provider.PostgreSql.Io;

/// <summary>
/// No-boxing <see cref="IParameterWriter"/> that appends generic <see cref="NpgsqlParameter{T}"/>
/// values (via <c>TypedValue</c>) to a command's collection. Positional placeholders (<c>$1</c>, <c>$2</c>,
/// …) bind by add order, so callers write parameters in ascending index order (research §2).
/// </summary>
internal sealed class PostgreSqlParameterWriter(NpgsqlParameterCollection parameters)
    : IParameterWriter
{
    public void Write<T>(int index, T value) => parameters.Add(ParameterOf(value));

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
