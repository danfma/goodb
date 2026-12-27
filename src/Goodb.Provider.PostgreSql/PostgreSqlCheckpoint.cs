using Goodb.Abstractions.Providers;

namespace Goodb.Provider.PostgreSql;

/// <summary>A savepoint inside what a <see cref="PostgreSqlSession"/> began (070).</summary>
internal sealed class PostgreSqlCheckpoint(PostgreSqlSession session, Savepoint savepoint)
    : IDbCheckpoint
{
    public ValueTask ReleaseAsync(CancellationToken cancellationToken = default) =>
        session.ReleaseAsync(savepoint, cancellationToken);

    public ValueTask RollbackAsync() => session.RollbackToAsync(savepoint);
}
