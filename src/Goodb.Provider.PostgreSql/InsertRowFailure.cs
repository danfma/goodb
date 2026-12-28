using System;
using Goodb.PostgreSql;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Recognizes PostgreSQL server-side failures raised for Feature 080 inserts (<c>on conflict (…) keep</c> over a list
/// and <c>returning … order by row</c>): the text PostgreSQL could not read as a boolean carries the marker.
/// </summary>
internal static class InsertRowFailure
{
    public static InvalidOperationException? Of(PostgresException failure)
    {
        if (failure.SqlState != PostgresErrorCodes.InvalidTextRepresentation)
        {
            return null;
        }

        if (
            failure.MessageText.Contains(
                InsertRowFailureMarker.KeptRowMissingValue,
                StringComparison.Ordinal
            )
        )
        {
            return new InvalidOperationException(
                InsertRowFailureMarker.KeptRowMissingMessage,
                failure
            );
        }

        if (
            failure.MessageText.Contains(
                InsertRowFailureMarker.OrderedRowUnmatchedValue,
                StringComparison.Ordinal
            )
        )
        {
            return new InvalidOperationException(
                InsertRowFailureMarker.OrderedRowUnmatchedMessage,
                failure
            );
        }

        return null;
    }
}
