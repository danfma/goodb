using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Goodb.Provider.Sqlite.Locking;

/// <summary>
/// Registry of active per-database FIFO write queues inside this process. An idle queue is evicted as soon as its last
/// holder releases it, so temporary databases leave nothing behind.
/// </summary>
internal sealed class WriteQueueRegistry
{
    private static readonly TimeSpan MaxTimerDueTime = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly Lock _lock = new();
    private readonly Dictionary<WriteQueueKey, Queue> _active = new();

    public static WriteQueueRegistry Default { get; } = new();

    public WriteTurn? TryAcquire(WriteQueueKey key)
    {
        ThrowIfEmpty(key);

        lock (_lock)
        {
            var queue = GetOrCreate(key);

            return queue.TryTakeImmediately() ? new WriteTurn(queue) : null;
        }
    }

    /// <summary>
    /// Waits in FIFO order for a write turn on <paramref name="key"/>, up to <paramref name="timeout"/>
    /// (<see cref="Timeout.InfiniteTimeSpan"/> means no limit; <see cref="TimeSpan.Zero"/> does not wait). Returns
    /// <see langword="null"/> if the timeout elapsed before a turn became available.
    /// </summary>
    public async ValueTask<WriteTurn?> WaitAsync(
        WriteQueueKey key,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        ThrowIfEmpty(key);
        ValidateTimeout(timeout);
        cancellationToken.ThrowIfCancellationRequested();

        if (timeout == TimeSpan.Zero)
        {
            return TryAcquire(key);
        }

        var completion = new TaskCompletionSource<WriteTurn?>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        var (immediate, waiter) = TryAcquireOrEnqueue(key, completion);

        if (immediate is not null)
        {
            return immediate;
        }

        try
        {
            using var timer = CreateTimer(waiter!, timeout);

            using var registration = cancellationToken.CanBeCanceled
                ? cancellationToken.Register(
                    static (state, token) => ((Waiter)state!).Cancel(token),
                    waiter
                )
                : default;

            return await completion.Task.ConfigureAwait(false);
        }
        catch
        {
            waiter!.Abandon();
            throw;
        }
    }

    private void Release(Queue queue)
    {
        var (next, turn) = ReleaseNext(queue);

        if (next is not null)
        {
            next.Grant(turn!);
        }
    }

    private bool TryCancelWaiter(Queue queue, Waiter waiter)
    {
        lock (_lock)
        {
            if (!waiter.TryClaim())
            {
                return false;
            }

            if (waiter.Node is { } node)
            {
                queue.Remove(node);
            }

            EvictIfIdle(queue);

            return true;
        }
    }

    private (Waiter? Next, WriteTurn? Turn) ReleaseNext(Queue queue)
    {
        lock (_lock)
        {
            var next = queue.ClaimNext();

            if (next is not null)
            {
                return (next, new WriteTurn(queue));
            }

            EvictIfIdle(queue);

            return (null, null);
        }
    }

    private (WriteTurn? Turn, Waiter? Waiter) TryAcquireOrEnqueue(
        WriteQueueKey key,
        TaskCompletionSource<WriteTurn?> completion
    )
    {
        lock (_lock)
        {
            var queue = GetOrCreate(key);

            if (queue.TryTakeImmediately())
            {
                return (new WriteTurn(queue), null);
            }

            var waiter = new Waiter(this, queue, completion);
            waiter.Attach(queue.Enqueue(waiter));

            return (null, waiter);
        }
    }

    private Queue GetOrCreate(WriteQueueKey key)
    {
        if (_active.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var created = new Queue(this, key);
        _active[key] = created;

        return created;
    }

    private void EvictIfIdle(Queue queue)
    {
        if (
            queue.IsIdle
            && _active.TryGetValue(queue.Key, out var current)
            && ReferenceEquals(current, queue)
        )
        {
            _active.Remove(queue.Key);
        }
    }

    private static Timer? CreateTimer(Waiter waiter, TimeSpan timeout)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            return null;
        }

        var dueTime = timeout > MaxTimerDueTime ? MaxTimerDueTime : timeout;

        return new Timer(
            static state => ((Waiter)state!).TimeOut(),
            waiter,
            dueTime,
            Timeout.InfiniteTimeSpan
        );
    }

    private static void ThrowIfEmpty(WriteQueueKey key)
    {
        if (key.IsEmpty)
        {
            throw new ArgumentException("A write queue key must not be empty.", nameof(key));
        }
    }

    private static void ValidateTimeout(TimeSpan timeout)
    {
        if (timeout != Timeout.InfiniteTimeSpan && timeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout),
                timeout,
                "Timeout must be non-negative or Timeout.InfiniteTimeSpan."
            );
        }
    }

    private sealed class Queue(WriteQueueRegistry registry, WriteQueueKey key) : IWriteTurnRelease
    {
        private readonly LinkedList<Waiter> _waiters = new();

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

        public LinkedListNode<Waiter> Enqueue(Waiter waiter) => _waiters.AddLast(waiter);

        public Waiter? ClaimNext()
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

        public void Remove(LinkedListNode<Waiter> node)
        {
            if (node.List == _waiters)
            {
                _waiters.Remove(node);
            }
        }

        public void Release() => registry.Release(this);
    }

    private sealed class Waiter(
        WriteQueueRegistry registry,
        Queue queue,
        TaskCompletionSource<WriteTurn?> completion
    )
    {
        private LinkedListNode<Waiter>? _node;
        private WriteTurn? _granted;
        private bool _completed;
        private int _abandoned;

        public LinkedListNode<Waiter>? Node => _node;

        public void Attach(LinkedListNode<Waiter> node) => _node = node;

        public bool TryClaim()
        {
            if (_completed)
            {
                return false;
            }

            _completed = true;

            return true;
        }

        public void Grant(WriteTurn turn)
        {
            Interlocked.Exchange(ref _granted, turn);

            if (Volatile.Read(ref _abandoned) != 0 || !completion.TrySetResult(turn))
            {
                Interlocked.Exchange(ref _granted, null)?.Dispose();
            }
        }

        public void TimeOut()
        {
            if (!registry.TryCancelWaiter(queue, this))
            {
                return;
            }

            completion.TrySetResult(null);
        }

        public void Cancel(CancellationToken cancellationToken)
        {
            if (!registry.TryCancelWaiter(queue, this))
            {
                return;
            }

            completion.TrySetCanceled(cancellationToken);
        }

        public void Abandon()
        {
            if (registry.TryCancelWaiter(queue, this))
            {
                completion.TrySetResult(null);

                return;
            }

            // Release already claimed this waiter: synchronize with Grant(turn) so the turn is never leaked.
            Interlocked.Exchange(ref _abandoned, 1);
            completion.TrySetResult(null);
            Interlocked.Exchange(ref _granted, null)?.Dispose();
        }
    }
}
