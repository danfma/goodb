using System;
using System.Threading;

namespace Goodb.Provider.Sqlite.Locking;

/// <summary>
/// A turn to hold the SQLite write lock of one database inside this process. Disposing it hands the turn to the next
/// waiting session in arrival order, preventing writers from starving behind sessions that write repeatedly.
/// </summary>
internal sealed class WriteTurn : IDisposable
{
    private IWriteTurnRelease? _owner;

    internal WriteTurn(IWriteTurnRelease owner) => _owner = owner;

    public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
}
