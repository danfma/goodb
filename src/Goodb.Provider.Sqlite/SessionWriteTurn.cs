using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Owns a <see cref="SqliteSession"/>'s active <see cref="WriteTurn"/> and coordinates wait cancellation when the
/// session is disposed while waiting in a <see cref="WriteQueue"/>.
/// </summary>
internal sealed class SessionWriteTurn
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

    public ValueTask AcquireAsync(
        WriteQueueRegistry registry,
        WriteQueueKey key,
        TimeSpan timeout,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfClosed();

        if (registry.TryAcquire(key) is { } immediate)
        {
            Accept(immediate);

            return ValueTask.CompletedTask;
        }

        if (timeout == TimeSpan.Zero)
        {
            SqliteException.ThrowExceptionForRC(raw.SQLITE_BUSY, null);
        }

        return AcquireContendedAsync(registry, key, timeout, cancellationToken);
    }

    public void Release() => TakeTurn()?.Dispose();

    public void Close() => CloseUnderLock()?.Dispose();

    private async ValueTask AcquireContendedAsync(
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

            var turn = await registry.AcquireAsync(key, timeout, waitToken).ConfigureAwait(false);

            if (turn is null)
            {
                SqliteException.ThrowExceptionForRC(raw.SQLITE_BUSY, null);
            }

            Accept(turn!);
        }
        catch (OperationCanceledException)
            when (IsClosed && !cancellationToken.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(SqliteSession));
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
            ObjectDisposedException.ThrowIf(_closed, typeof(SqliteSession));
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
        var accepted = TryStoreTurn(turn);

        if (!accepted)
        {
            turn.Dispose();
            throw new ObjectDisposedException(nameof(SqliteSession));
        }
    }

    private bool TryStoreTurn(WriteTurn turn)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return false;
            }

            _turn = turn;

            return true;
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

    private void ThrowIfClosed() =>
        ObjectDisposedException.ThrowIf(IsClosed, typeof(SqliteSession));
}
