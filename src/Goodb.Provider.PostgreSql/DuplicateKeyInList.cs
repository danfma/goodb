using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.ListInserts;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Recognizes PostgreSQL failures raised for a key repeated in the list of an upsert: either a <c>22P02</c> carrying
/// <see cref="DuplicateKeyMarker"/> (with the zero-based position of the second item) or a <c>21000</c> cardinality
/// violation on a statement that declared <c>PreparedStatement.DuplicateKeyInList</c>.
/// </summary>
internal static class DuplicateKeyInList
{
    public static DuplicateKeyInListException? Of(
        PostgresException failure,
        PreparedStatement? statement
    )
    {
        if (
            failure.SqlState == PostgresErrorCodes.InvalidTextRepresentation
            && DuplicateKeyMarker.Read(failure.MessageText)
                is var (entity, members, parameter, position)
        )
        {
            return new DuplicateKeyInListException(entity, members, position, parameter, failure);
        }

        if (
            failure.SqlState == PostgresErrorCodes.CardinalityViolation
            && string.IsNullOrEmpty(failure.Where)
            && statement?.DuplicateKeyInList is { } factory
        )
        {
            return factory(failure);
        }

        return null;
    }
}
