using Goodb.Abstractions.Providers;

namespace Goodb.Core.Persistence.Logging;

/// <summary>A savepoint whose release and rollback are logged (050).</summary>
internal sealed class LoggedCheckpoint(IDbCheckpoint checkpoint, LoggedSession session)
    : IDbCheckpoint
{
    public ValueTask ReleaseAsync(CancellationToken cancellationToken = default) =>
        session.ObserveAsync(
            checkpoint.ReleaseAsync,
            "commit",
            SqlLogMessages.SavepointReleased,
            cancellationToken
        );

    public ValueTask RollbackAsync() =>
        session.ObserveAsync(
            _ => checkpoint.RollbackAsync(),
            "rollback",
            SqlLogMessages.SavepointRolledBack,
            CancellationToken.None
        );
}
