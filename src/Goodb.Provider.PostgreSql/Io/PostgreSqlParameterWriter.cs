using System;
using System.Collections.Generic;
using System.Linq;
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

    public void WriteList<T>(int index, IReadOnlyList<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        switch (values)
        {
            // Npgsql sends a byte[] as bytea, and the column of a Byte is a smallint.
            case IReadOnlyList<byte> bytes:
                Write(index, bytes.Select(x => (short)x).ToArray());
                break;
            case IReadOnlyList<char> characters:
                Write(index, characters.Select(x => x.ToString()).ToArray());
                break;
            case IReadOnlyList<DateTime> instants:
                Write(index, instants.Select(x => UtcInstant.From(x).Value).ToArray());
                break;
            default:
                Write(index, values.ToArray());
                break;
        }
    }
}
