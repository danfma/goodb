using System;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Persistence;

/// <summary>
/// A savepoint inside the transaction of a session (070). Committing releases it; leaving without that rolls back to it,
/// and the transaction is then as it was, its commit allowed as before.
/// </summary>
internal sealed class CheckpointTransaction(
    SessionTransaction outer,
    IDbCheckpoint savepoint,
    bool wasRollbackOnly
) : ISessionTransaction
{
    private bool _completed;

    public ISession Session => outer.Session;

    public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfCompleted();

        // A call since the savepoint failed: it stays open, for its disposal to roll back.
        if (outer.IsRollbackOnly && !wasRollbackOnly)
        {
            throw new InvalidOperationException(
                "The checkpoint cannot be committed because a call inside it failed. Dispose it to undo it."
            );
        }

        outer.ThrowIfEnded();
        await outer.ObserveAsync(savepoint.ReleaseAsync(cancellationToken)).ConfigureAwait(false);

        // Only now: a release that failed or was cancelled leaves the savepoint for the disposal to roll back.
        _completed = true;
    }

    public async ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfCompleted();
        _completed = true;
        await outer.UndoCheckpointAsync(savepoint, wasRollbackOnly).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_completed)
        {
            return;
        }

        try
        {
            await RollbackAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Throwing here would replace the exception that is already leaving the caller's block. The commit of the
            // transaction stays forbidden.
        }
    }

    private void ThrowIfCompleted()
    {
        if (_completed)
        {
            throw new InvalidOperationException("The transaction has already completed.");
        }
    }
}
