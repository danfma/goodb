using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// One session waiting in a <see cref="WriteQueue"/>. At most one outcome wins under the registry lock: a granted
/// <see cref="WriteTurn"/>, a timeout, cancellation, or abandonment after setup failure.
/// </summary>
internal sealed class WriteWaiter(
    WriteQueueRegistry registry,
    WriteQueue queue,
    TaskCompletionSource<WriteTurn?> completion
)
{
    private LinkedListNode<WriteWaiter>? _node;
    private WriteTurn? _granted;
    private bool _completed;
    private int _abandoned;

    public LinkedListNode<WriteWaiter>? Node => _node;

    public void Attach(LinkedListNode<WriteWaiter> node) => _node = node;

    // Called under the registry lock.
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
