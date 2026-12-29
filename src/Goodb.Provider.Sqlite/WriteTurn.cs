using System;
using System.Threading;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// A turn to hold the SQLite write lock of one database inside this process. Disposing it hands the turn to the next
/// waiting session in arrival order, preventing writers from starving behind sessions that write repeatedly.
/// </summary>
internal sealed class WriteTurn : IDisposable
{
    private readonly WriteQueueRegistry _registry;

    private WriteQueue? _queue;

    internal WriteTurn(WriteQueueRegistry registry, WriteQueue queue)
    {
        _registry = registry;
        _queue = queue;
    }

    public void Dispose()
    {
        var queue = Interlocked.Exchange(ref _queue, null);

        if (queue is not null)
        {
            _registry.Release(queue);
        }
    }
}
