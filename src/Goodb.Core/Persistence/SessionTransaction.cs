using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Persistence;

/// <summary>The transaction a <see cref="Session"/> began, for as long as it is active.</summary>
internal sealed class SessionTransaction(Session session, IDbSession db) : ISessionTransaction
{
    private bool _completed;
    private bool _rollbackOnly;
    private int _commitBegun;

    public ISession Session => session;

    /// <summary>Whether part of the work done inside the transaction is missing.</summary>
    public bool IsRollbackOnly => _rollbackOnly;

    public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfNotCommittable();

        // Refused here: the finally of a second commit would end the transaction of the first. It is never taken back,
        // for the commit ends this transaction whatever comes of it. A port whose connection fell keeps its own, which
        // nothing can use any more.
        if (Interlocked.CompareExchange(ref _commitBegun, 1, 0) != 0)
        {
            throw new InvalidOperationException("The transaction is already being committed.");
        }

        try
        {
            await db.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            End();
        }
    }

    public async ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfEnded();

        // Asked before the call: the commit may end between the refusal of this rollback and the filter below.
        var commitIsWaiting = Volatile.Read(ref _commitBegun) != 0;

        try
        {
            await db.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
        catch when (!commitIsWaiting)
        {
            End();
            throw;
        }

        End();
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
            // Throwing here would replace the exception that is already leaving the caller's block. Nothing was
            // committed by this call. A commit that was not awaited and still waits goes on, and ends the
            // transaction as it turns out.
        }
    }

    /// <summary>Refuses to go on when the transaction has ended.</summary>
    public void ThrowIfEnded()
    {
        if (_completed)
        {
            throw new InvalidOperationException("The transaction has already completed.");
        }
    }

    /// <summary>Refuses to go on when the transaction ended or part of its work is missing.</summary>
    public void ThrowIfNotCommittable()
    {
        ThrowIfEnded();

        if (_rollbackOnly)
        {
            throw new InvalidOperationException(
                "The transaction cannot be committed because a call inside it failed or a joined "
                    + "transaction was not committed. Dispose it and run the whole unit of work again."
            );
        }
    }

    /// <summary>Forbids the commit: part of the work done inside the transaction is missing.</summary>
    public void ForbidCommit() => _rollbackOnly = true;

    /// <summary>Sets a savepoint inside the transaction, whose failures it then undoes alone.</summary>
    public async ValueTask<ISessionTransaction> SetCheckpointAsync(
        CancellationToken cancellationToken
    )
    {
        ThrowIfEnded();

        var wasRollbackOnly = _rollbackOnly;

        // Not observed: nothing has run since, and a transaction that cannot take a savepoint refuses what follows.
        var savepoint = await db.SetCheckpointAsync(cancellationToken).ConfigureAwait(false);

        return new CheckpointTransaction(this, savepoint, wasRollbackOnly);
    }

    /// <summary>
    /// Rolls back to the savepoint of a checkpoint, and gives the commit back what it was allowed before it.
    /// </summary>
    public async ValueTask UndoCheckpointAsync(IDbCheckpoint savepoint, bool wasRollbackOnly)
    {
        // The savepoint went with the transaction, which may have kept what it held: no rollback is reported.
        ThrowIfEnded();

        // Kept when the rollback fails: what was done since the savepoint may still be there.
        ForbidCommit();
        await savepoint.RollbackAsync().ConfigureAwait(false);
        _rollbackOnly = wasRollbackOnly;
    }

    /// <summary>Ends the transaction without driver I/O, when the session that owns it is disposed.</summary>
    public void Abandon() => _completed = true;

    /// <summary>Awaits a call made inside the transaction, forbidding the commit when it fails.</summary>
    public async ValueTask<TResult> ObserveAsync<TResult>(ValueTask<TResult> call)
    {
        try
        {
            return await call.ConfigureAwait(false);
        }
        catch
        {
            ForbidCommit();
            throw;
        }
    }

    /// <summary>Awaits a call without a result, as <see cref="ObserveAsync{TResult}(ValueTask{TResult})"/> does.</summary>
    public async ValueTask ObserveAsync(ValueTask call)
    {
        try
        {
            await call.ConfigureAwait(false);
        }
        catch
        {
            ForbidCommit();
            throw;
        }
    }

    /// <summary>Streams rows read inside the transaction, forbidding the commit when the read fails.</summary>
    public async IAsyncEnumerable<TRow> ObserveAsync<TRow>(
        IAsyncEnumerable<TRow> rows,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var enumerator = rows.GetAsyncEnumerator(cancellationToken);

        try
        {
            while (await ObserveAsync(enumerator.MoveNextAsync()).ConfigureAwait(false))
            {
                yield return enumerator.Current;
            }
        }
        finally
        {
            // A caller that stops early leaves rows unread: an error among them only surfaces here.
            await ObserveDisposalAsync(enumerator).ConfigureAwait(false);
        }
    }

    private async ValueTask ObserveDisposalAsync(IAsyncDisposable disposable)
    {
        try
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            ForbidCommit();
            throw;
        }
    }

    // A rollback that fails while a commit waits does not come here: that commit ends the transaction, whether it goes on
    // (PostgreSQL refused the rollback) or fails (SQLite had rolled back when the token of the call was cancelled). A
    // rollback can give up a commit that waits, so both come here, and the session may have begun another transaction by
    // the time the second one does: that one is not this one's to end.
    private void End()
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        session.TransactionEnded();
    }
}
