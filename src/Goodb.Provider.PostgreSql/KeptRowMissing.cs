using System;
using Goodb.PostgreSql;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Recognizes the server-side failure of <c>on conflict (…) keep</c> over a list when a row is neither inserted nor
/// visible (080 FR-019, FR-021): the text PostgreSQL could not read as a boolean carries the marker.
/// </summary>
internal static class KeptRowMissing
{
    public static InvalidOperationException? Of(PostgresException failure) =>
        failure.SqlState == PostgresErrorCodes.InvalidTextRepresentation
        && failure.MessageText.Contains(KeptRowMissingMarker.Value, StringComparison.Ordinal)
            ? new InvalidOperationException(KeptRowMissingMarker.Message, failure)
            : null;
}
