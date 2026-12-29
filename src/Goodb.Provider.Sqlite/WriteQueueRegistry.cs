using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Registry of active per-database <see cref="WriteQueue"/> instances. An idle queue is removed as soon as its last
/// holder releases it, so temporary databases leave nothing behind.
/// </summary>
internal sealed class WriteQueueRegistry
{
    private static readonly TimeSpan MaxTimerDueTime = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly Lock _lock = new();
    private readonly Dictionary<WriteQueueKey, WriteQueue> _active = new();

    public static WriteQueueRegistry Default { get; } = new();

    public WriteTurn? TryAcquire(WriteQueueKey key)
    {
        ThrowIfEmpty(key);

        lock (_lock)
        {
            var queue = GetOrCreate(key);

            return queue.TryTakeImmediately() ? new WriteTurn(this, queue) : null;
        }
    }

    /// <summary>
    /// Waits in FIFO order for a write turn on <paramref name="key"/>, up to <paramref name="timeout"/>
    /// (<see cref="Timeout.InfiniteTimeSpan"/> means no limit; <see cref="TimeSpan.Zero"/> does not wait). Returns
    /// <see langword="null"/> if the timeout elapsed before a turn became available.
    /// </summary>
    public ValueTask<WriteTurn?> AcquireAsync(
        WriteQueueKey key,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        ThrowIfEmpty(key);
        ValidateTimeout(timeout);
        cancellationToken.ThrowIfCancellationRequested();

        if (TryAcquire(key) is { } immediate)
        {
            return ValueTask.FromResult<WriteTurn?>(immediate);
        }

        if (timeout == TimeSpan.Zero)
        {
            return ValueTask.FromResult<WriteTurn?>(null);
        }

        return AcquireContendedAsync(key, timeout, cancellationToken);
    }

    internal void Release(WriteQueue queue)
    {
        var (next, turn) = ReleaseNext(queue);

        if (next is not null)
        {
            next.Grant(turn!);
        }
    }

    internal bool TryCancelWaiter(WriteQueue queue, WriteWaiter waiter)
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

    private (WriteWaiter? Next, WriteTurn? Turn) ReleaseNext(WriteQueue queue)
    {
        lock (_lock)
        {
            var next = queue.ClaimNext();

            if (next is not null)
            {
                return (next, new WriteTurn(this, queue));
            }

            EvictIfIdle(queue);

            return (null, null);
        }
    }

    private (WriteTurn? Turn, WriteWaiter? Waiter) TryAcquireOrEnqueue(
        WriteQueueKey key,
        TaskCompletionSource<WriteTurn?> completion
    )
    {
        lock (_lock)
        {
            var queue = GetOrCreate(key);

            if (queue.TryTakeImmediately())
            {
                return (new WriteTurn(this, queue), null);
            }

            var waiter = new WriteWaiter(this, queue, completion);
            waiter.Attach(queue.Enqueue(waiter));

            return (null, waiter);
        }
    }

    private WriteQueue GetOrCreate(WriteQueueKey key)
    {
        if (_active.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var created = new WriteQueue(key);
        _active[key] = created;

        return created;
    }

    private void EvictIfIdle(WriteQueue queue)
    {
        if (queue.IsIdle)
        {
            _active.Remove(queue.Key);
        }
    }

    private async ValueTask<WriteTurn?> AcquireContendedAsync(
        WriteQueueKey key,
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

        try
        {
            using var timer = CreateTimer(waiter!, timeout);

            using var registration = cancellationToken.CanBeCanceled
                ? cancellationToken.Register(
                    static (state, token) => ((WriteWaiter)state!).Cancel(token),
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

    private static Timer? CreateTimer(WriteWaiter waiter, TimeSpan timeout)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            return null;
        }

        var dueTime = timeout > MaxTimerDueTime ? MaxTimerDueTime : timeout;

        return new Timer(
            static state => ((WriteWaiter)state!).TimeOut(),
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
}
