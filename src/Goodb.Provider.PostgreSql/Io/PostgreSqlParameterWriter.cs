using Goodb.Abstractions.Mapping;
using Goodb.Abstractions.Querying;
using Npgsql;

namespace Goodb.Provider.PostgreSql.Io;

/// <summary>
/// No-boxing <see cref="IParameterWriter"/> that appends generic <see cref="NpgsqlParameter{T}"/>
/// values (via <c>TypedValue</c>) to a command's collection. Positional placeholders (<c>$1</c>, <c>$2</c>,
/// …) bind by add order, so callers write parameters in ascending index order (research §2).
/// </summary>
internal sealed class PostgreSqlParameterWriter(NpgsqlParameterCollection parameters)
    : IParameterWriter
{
    // A UTC DateTime is sent as timestamptz; Npgsql would send any other kind as a time without a zone.
    public void Write<T>(int index, T value) =>
        parameters.Add(
            value is DateTime instant
                ? new NpgsqlParameter<DateTime> { TypedValue = UtcInstant.From(instant) }
                : new NpgsqlParameter<T> { TypedValue = value }
        );
}
