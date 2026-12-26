using Goodb.Abstractions.Sessions;
using Goodb.SharedParts;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Recognizes the failure of a statement whose key has another shared part than the row (040): the text it could not
/// read as a boolean names the member.
/// </summary>
internal static class SharedPartMismatch
{
    public static SharedPartMismatchException? Of(PostgresException failure) =>
        failure.SqlState == PostgresErrorCodes.InvalidTextRepresentation
        && SharedPartMarker.Read(failure.MessageText) is var (entity, reference, member)
            ? new SharedPartMismatchException(entity, reference, member, failure)
            : null;
}
