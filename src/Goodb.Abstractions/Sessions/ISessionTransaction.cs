namespace Goodb.Abstractions.Sessions;

/// <summary>
/// An explicit transaction of an <see cref="ISession"/>. While it is active, every call on its session runs
/// inside it; nothing has to be passed around. Disposing it without <see cref="CommitAsync"/> rolls it back.
/// </summary>
/// <remarks>
/// When a call inside the transaction fails, the transaction can only be rolled back: committing it throws
/// instead of silently persisting nothing or only part of the work.
/// <para>
/// A transaction obtained by joining an active one (<see cref="ISession.JoinOrBeginTransactionAsync"/>) does not
/// end it: its commit reports that this part is done, its rollback makes the outer transaction impossible to
/// commit, and in both cases later calls still run inside the outer transaction until that one ends.
/// </para>
/// </remarks>
public interface ISessionTransaction : IAsyncDisposable
{
    /// <summary>The session whose calls run inside this transaction.</summary>
    ISession Session { get; }

    /// <summary>Commits the transaction. Later calls on the session commit on their own again.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when committed.</returns>
    /// <exception cref="InvalidOperationException">
    /// The transaction has already completed, or a call inside it failed.
    /// </exception>
    ValueTask CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>Rolls back the transaction. Later calls on the session commit on their own again.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when rolled back.</returns>
    /// <exception cref="InvalidOperationException">The transaction has already completed.</exception>
    ValueTask RollbackAsync(CancellationToken cancellationToken = default);
}
