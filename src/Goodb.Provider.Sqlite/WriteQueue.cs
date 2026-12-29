using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Strict FIFO queue of writers targeting the same SQLite database in this process. An idle queue is removed from the
/// registry as soon as its last holder releases it, so temporary databases leave nothing behind.
/// </summary>
internal sealed class WriteQueue
{
    private static readonly StringComparer KeyComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static readonly Lock RegistryLock = new();
    private static readonly Dictionary<string, WriteQueue> Active = new(KeyComparer);

    private readonly string _key;
    private readonly LinkedList<Waiter> _waiters = new();

    private bool _held;

    private WriteQueue(string key) => _key = key;

    /// <summary>
    /// Waits in FIFO order for a write turn on <paramref name="key"/>, up to <paramref name="timeout"/>
    /// (<see cref="TimeSpan.Zero"/> means no limit). Returns <see langword="null"/> if the timeout elapsed before a
    /// turn became available.
    /// </summary>
    public static ValueTask<WriteTurn?> AcquireAsync(
        string key,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (TryAcquireImmediately(key) is { } immediate)
        {
            return ValueTask.FromResult<WriteTurn?>(immediate);
        }

        return AcquireContendedAsync(key, timeout, cancellationToken);
    }

    internal void Release()
    {
        var (next, turn) = ReleaseNext();

        if (next is not null)
        {
            next.Grant(turn!);
        }
    }

    private (Waiter? Next, WriteTurn? Turn) ReleaseNext()
    {
        lock (RegistryLock)
        {
            while (_waiters.First is { } node)
            {
                _waiters.RemoveFirst();

                if (node.Value.TryClaim())
                {
                    return (node.Value, new WriteTurn(this));
                }
            }

            _held = false;
            Active.Remove(_key);

            return (null, null);
        }
    }

    private void RemoveNode(LinkedListNode<Waiter> node)
    {
        if (node.List == _waiters)
        {
            _waiters.Remove(node);
        }

        if (!_held && _waiters.Count == 0)
        {
            Active.Remove(_key);
        }
    }

    private static WriteTurn? TryAcquireImmediately(string key)
    {
        lock (RegistryLock)
        {
            var queue = GetOrCreate(key);

            if (queue._held)
            {
                return null;
            }

            queue._held = true;

            return new WriteTurn(queue);
        }
    }

    private static (WriteTurn? Turn, Waiter? Waiter) TryAcquireOrEnqueue(
        string key,
        TaskCompletionSource<WriteTurn?> completion
    )
    {
        lock (RegistryLock)
        {
            var queue = GetOrCreate(key);

            if (!queue._held)
            {
                queue._held = true;

                return (new WriteTurn(queue), null);
            }

            var waiter = new Waiter(queue, completion);
            waiter.Attach(queue._waiters.AddLast(waiter));

            return (null, waiter);
        }
    }

    private static WriteQueue GetOrCreate(string key)
    {
        if (!Active.TryGetValue(key, out var queue))
        {
            queue = new WriteQueue(key);
            Active[key] = queue;
        }

        return queue;
    }

    private static async ValueTask<WriteTurn?> AcquireContendedAsync(
        string key,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        var completion = new TaskCompletionSource<WriteTurn?>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        var (immediate, waiter) = TryAcquireOrEnqueue(key, completion);

        if (immediate is not null)
        {
            return immediate;
        }

        using var timer =
            timeout > TimeSpan.Zero
                ? new Timer(
                    static state => ((Waiter)state!).TimeOut(),
                    waiter,
                    timeout,
                    Timeout.InfiniteTimeSpan
                )
                : null;

        using var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(
                static (state, token) => ((Waiter)state!).Cancel(token),
                waiter
            )
            : default;

        return await completion.Task.ConfigureAwait(false);
    }

    private sealed class Waiter(WriteQueue queue, TaskCompletionSource<WriteTurn?> completion)
    {
        private LinkedListNode<Waiter>? _node;
        private bool _completed;

        public void Attach(LinkedListNode<Waiter> node) => _node = node;

        // Called under RegistryLock.
        public bool TryClaim()
        {
            if (_completed)
            {
                return false;
            }

            _completed = true;

            return true;
        }

        public void Grant(WriteTurn turn) => completion.TrySetResult(turn);

        public void TimeOut()
        {
            if (!TryCompleteUnderLock())
            {
                return;
            }

            completion.TrySetResult(null);
        }

        public void Cancel(CancellationToken cancellationToken)
        {
            if (!TryCompleteUnderLock())
            {
                return;
            }

            completion.TrySetCanceled(cancellationToken);
        }

        private bool TryCompleteUnderLock()
        {
            lock (RegistryLock)
            {
                if (_completed)
                {
                    return false;
                }

                _completed = true;

                if (_node is { } node)
                {
                    queue.RemoveNode(node);
                }

                return true;
            }
        }
    }
}
