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
/// <para>
/// In a session that was created with a transaction of the application, this is a savepoint of it. Its commit keeps the work
/// for the application to commit or roll back, its rollback undoes that work alone, and later calls run in the transaction
/// of the application. When it cannot be undone alone, as when a reader of the application still runs on PostgreSQL, nothing
/// of the whole transaction is saved, and <see cref="CommitAsync"/> and <see cref="RollbackAsync"/> say so with an
/// <see cref="InvalidOperationException"/>.
/// </para>
/// <para>
/// One of <see cref="ISession.BeginCheckpointAsync"/> is a savepoint of the active transaction (070). Its rollback undoes
/// that work alone, and the active transaction can still be committed. A commit of it that fails leaves it open, and
/// disposing it rolls back to it. Once the active transaction has ended, nothing is left to roll back to, and
/// <see cref="RollbackAsync"/> throws.
/// </para>
/// <para>
/// The session runs one call at a time, the commit of its transaction included. A rollback gives up a commit that
/// waits (see <see cref="RollbackAsync"/>).
/// </para>
/// </remarks>
public interface ISessionTransaction : IAsyncDisposable
{
    /// <summary>The session whose calls run inside this transaction.</summary>
    ISession Session { get; }

    /// <summary>
    /// Commits the transaction. Later calls on the session commit on their own again, unless the transaction is a savepoint.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when committed.</returns>
    /// <exception cref="InvalidOperationException">
    /// The transaction has already completed, a call inside it failed, or a rollback gave up the commit while it waited.
    /// Or a savepoint could not be undone, and the transaction of the application ended with nothing saved.
    /// Or another commit of it still waits: the transaction has not ended then, and that commit ends it.
    /// </exception>
    /// <exception cref="System.Data.Common.DbException">
    /// The database refused the commit, or did not answer it. The transaction has completed.
    /// </exception>
    /// <exception cref="LostTransactionException">
    /// The connection had fallen before the commit was sent, and nothing was committed. The transaction has completed.
    /// </exception>
    ValueTask CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Rolls back the transaction. Later calls on the session commit on their own again, unless the transaction is a
    /// savepoint.
    /// </summary>
    /// <remarks>
    /// Made while <see cref="CommitAsync"/> waits for a lock, it gives that commit up: the commit then fails. The
    /// commit may already have won, and its result says which of the two happened. Not every provider takes this
    /// second call: one that refuses it throws the exception of its driver, and the commit goes on. The transaction
    /// then stays active until that commit ends it, whether it succeeds or fails, also when the refused rollback is that of
    /// disposing the transaction: await the commit before going on.
    /// </remarks>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when rolled back.</returns>
    /// <exception cref="InvalidOperationException">
    /// The transaction has already completed, or is a savepoint that could not be undone, so that the transaction of the
    /// application ended with nothing saved.
    /// </exception>
    ValueTask RollbackAsync(CancellationToken cancellationToken = default);
}
