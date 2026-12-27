using Goodb.Abstractions.Providers;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// A savepoint inside what a <see cref="SqliteSession"/> began (070). A savepoint takes no lock, so nothing is waited
/// for.
/// </summary>
internal sealed class SqliteCheckpoint(SqliteSession session, UnitSql statements) : IDbCheckpoint
{
    public ValueTask ReleaseAsync(CancellationToken cancellationToken = default) =>
        session.ReleaseAsync(statements, cancellationToken);

    public ValueTask RollbackAsync() => session.RollbackToAsync(statements);
}
