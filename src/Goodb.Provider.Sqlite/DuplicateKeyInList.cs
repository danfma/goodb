using Goodb.Abstractions.Sessions;
using Goodb.ListInserts;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Recognizes SQLite failures raised by <c>goodb_shared_part_mismatch</c> carrying <see cref="DuplicateKeyMarker"/>.
/// </summary>
internal static class DuplicateKeyInList
{
    public static DuplicateKeyInListException? Of(SqliteException failure) =>
        failure.SqliteErrorCode == raw.SQLITE_ERROR
        && DuplicateKeyMarker.Read(failure.Message) is var (entity, members, parameter, position)
            ? new DuplicateKeyInListException(entity, members, position, parameter, failure)
            : null;
}
