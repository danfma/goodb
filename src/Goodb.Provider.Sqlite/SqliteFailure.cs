using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Translates SQLite database failures carrying a Goodb marker into the typed Goodb exception, or returns
/// <see langword="null"/> to let the <see cref="SqliteException"/> propagate unchanged.
/// </summary>
internal static class SqliteFailure
{
    public static Exception? Translate(SqliteException failure) =>
        (Exception?)SharedPartMismatch.Of(failure) ?? DuplicateKeyInList.Of(failure);
}
