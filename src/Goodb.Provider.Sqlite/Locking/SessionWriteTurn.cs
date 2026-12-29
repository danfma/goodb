using System;
using System.Threading;
using System.Threading.Tasks;

namespace Goodb.Provider.Sqlite.Locking;

/// <summary>
/// Owns one session's active <see cref="WriteTurn"/> and cancels an in-flight wait immediately when the session is
/// closed.
/// </summary>
internal sealed class SessionWriteTurn(Type ownerType)
{
    private readonly Lock _gate = new();

    private WriteTurn? _turn;
    private CancellationTokenSource? _waitCancellation;
    private bool _closed;

    private bool IsClosed
    {
        get
        {
            lock (_gate)
            {
                return _closed;
            }
        }
    }

    public ValueTask<bool> TryAcquireAsync(
        WriteQueueRegistry registry,
        WriteQueueKey key,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureCanAcquire();

        if (registry.TryAcquire(key) is { } immediate)
        {
            Accept(immediate);

            return ValueTask.FromResult(true);
        }

        if (timeout == TimeSpan.Zero)
        {
            return ValueTask.FromResult(false);
        }

        return WaitContendedAsync(registry, key, timeout, cancellationToken);
    }

    public void Release() => TakeTurn()?.Dispose();

    public void Close() => CloseUnderLock()?.Dispose();

    private async ValueTask<bool> WaitContendedAsync(
        WriteQueueRegistry registry,
        WriteQueueKey key,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        try
        {
            var waitToken = RegisterWait(linked);

            var turn = await registry.WaitAsync(key, timeout, waitToken).ConfigureAwait(false);

            if (turn is null)
            {
                return false;
            }

            Accept(turn);

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (OperationCanceledException) when (IsClosed)
        {
            throw new ObjectDisposedException(ownerType.FullName);
        }
        finally
        {
            UnregisterWait(linked);
        }
    }

    private CancellationToken RegisterWait(CancellationTokenSource linked)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, ownerType);
            _waitCancellation = linked;

            return linked.Token;
        }
    }

    private void UnregisterWait(CancellationTokenSource linked)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_waitCancellation, linked))
            {
                _waitCancellation = null;
            }
        }

        linked.Dispose();
    }

    private void Accept(WriteTurn turn)
    {
        var status = TryStoreTurn(turn);

        if (status == StoreStatus.Stored)
        {
            return;
        }

        turn.Dispose();

        if (status == StoreStatus.AlreadyHeld)
        {
            throw new InvalidOperationException("The session already holds a write turn.");
        }

        throw new ObjectDisposedException(ownerType.FullName);
    }

    private StoreStatus TryStoreTurn(WriteTurn turn)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return StoreStatus.Closed;
            }

            if (_turn is not null)
            {
                return StoreStatus.AlreadyHeld;
            }

            _turn = turn;

            return StoreStatus.Stored;
        }
    }

    private WriteTurn? TakeTurn()
    {
        lock (_gate)
        {
            var turn = _turn;
            _turn = null;

            return turn;
        }
    }

    private WriteTurn? CloseUnderLock()
    {
        lock (_gate)
        {
            _closed = true;
            _waitCancellation?.Cancel();
            _waitCancellation = null;

            var turn = _turn;
            _turn = null;

            return turn;
        }
    }

    private void EnsureCanAcquire()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, ownerType);

            if (_turn is not null || _waitCancellation is not null)
            {
                throw new InvalidOperationException(
                    "The session already holds or is waiting for a write turn."
                );
            }
        }
    }

    private enum StoreStatus
    {
        Stored,
        Closed,
        AlreadyHeld,
    }
}
