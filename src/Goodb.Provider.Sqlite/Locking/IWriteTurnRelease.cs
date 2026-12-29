namespace Goodb.Provider.Sqlite.Locking;

/// <summary>
/// Releases a write turn back to its owning FIFO queue.
/// </summary>
internal interface IWriteTurnRelease
{
    void Release();
}
