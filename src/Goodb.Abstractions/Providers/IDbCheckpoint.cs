namespace Goodb.Abstractions.Providers;

/// <summary>Driver port: a savepoint inside what <see cref="IDbSession.BeginAsync(CancellationToken)"/> began (070).</summary>
public interface IDbCheckpoint
{
    /// <summary>Releases the savepoint, which keeps what was done since it for the transaction to decide.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when released.</returns>
    ValueTask ReleaseAsync(CancellationToken cancellationToken = default);

    /// <summary>Undoes what was done since the savepoint, and ends it. It is not cancelled.</summary>
    /// <returns>A task that completes when rolled back.</returns>
    /// <exception cref="InvalidOperationException">
    /// It cannot be rolled back to. A transaction of the application is then ended with nothing saved (051).
    /// </exception>
    /// <exception cref="System.Data.Common.DbException">The database refused it.</exception>
    ValueTask RollbackAsync();
}
