using Goodb.Abstractions.Querying;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Translates PostgreSQL database failures that carry a Goodb marker or a known cardinality signal into the typed
/// Goodb exception, or returns <see langword="null"/> to let the <see cref="PostgresException"/> propagate unchanged.
/// </summary>
internal static class PostgreSqlFailure
{
    public static Exception? Translate(PostgresException failure, PreparedStatement? statement) =>
        (Exception?)SharedPartMismatch.Of(failure)
        ?? (Exception?)DuplicateKeyInList.Of(failure, statement)
        ?? InsertRowFailure.Of(failure);
}
