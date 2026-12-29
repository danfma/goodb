using System.Collections.Generic;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Strict FIFO queue of writers targeting a single SQLite database. Accessed exclusively under the owning
/// <see cref="WriteQueueRegistry"/> lock.
/// </summary>
internal sealed class WriteQueue(WriteQueueKey key)
{
    private readonly LinkedList<WriteWaiter> _waiters = new();

    private bool _held;

    public WriteQueueKey Key => key;

    public bool IsIdle => !_held && _waiters.Count == 0;

    public bool TryTakeImmediately()
    {
        if (_held)
        {
            return false;
        }

        _held = true;

        return true;
    }

    public LinkedListNode<WriteWaiter> Enqueue(WriteWaiter waiter) => _waiters.AddLast(waiter);

    public WriteWaiter? ClaimNext()
    {
        while (_waiters.First is { } node)
        {
            _waiters.RemoveFirst();

            if (node.Value.TryClaim())
            {
                return node.Value;
            }
        }

        _held = false;

        return null;
    }

    public void Remove(LinkedListNode<WriteWaiter> node)
    {
        if (node.List == _waiters)
        {
            _waiters.Remove(node);
        }
    }
}
