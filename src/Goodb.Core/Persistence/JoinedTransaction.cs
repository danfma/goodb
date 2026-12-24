using System;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Persistence;

/// <summary>
/// A unit of work that joined a transaction someone else began. It never ends that transaction: its commit
/// only reports that its part is done, and leaving without it forbids the outer commit.
/// </summary>
internal sealed class JoinedTransaction(SessionTransaction outer) : ISessionTransaction
{
    private bool _completed;

    public ISession Session => outer.Session;

    public ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        Complete();
        outer.ThrowIfNotCommittable();
        return ValueTask.CompletedTask;
    }

    public ValueTask RollbackAsync(CancellationToken cancellationToken = default)
    {
        Complete();
        outer.ForbidCommit();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _completed ? ValueTask.CompletedTask : RollbackAsync();

    private void Complete()
    {
        if (_completed)
        {
            throw new InvalidOperationException("The transaction has already completed.");
        }

        _completed = true;
    }
}
