using Goodb.Abstractions.Providers;
using Goodb.Core.Persistence;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// A checkpoint inside a session-owned PostgreSQL transaction whose <c>SAVEPOINT</c> and <c>RELEASE SAVEPOINT</c>
/// travel with statements instead of taking separate round trips.
/// </summary>
internal sealed class DeferredCheckpoint(
    PostgreSqlSession session,
    IPostgreSqlUnit unit,
    SavepointName name,
    int sequence
) : IDbCheckpoint
{
    public IPostgreSqlUnit Unit => unit;

    public SavepointName Name => name;

    public int Sequence => sequence;

    public bool IsSent { get; private set; }

    public bool IsSuperseded { get; private set; }

    public ValueTask ReleaseAsync(CancellationToken cancellationToken = default) =>
        session.ReleaseDeferredAsync(this, cancellationToken);

    public ValueTask RollbackAsync() => session.RollbackDeferredAsync(this);

    public void MarkSent() => IsSent = true;

    public void MarkSuperseded() => IsSuperseded = true;

    public Task ReleaseOnServerAsync(CancellationToken cancellationToken) =>
        unit.Transaction.ReleaseAsync(name, cancellationToken);

    public async Task RollbackOnServerAsync()
    {
        await unit.Transaction.RollbackAsync(name, CancellationToken.None).ConfigureAwait(false);
        await unit.Transaction.ReleaseAsync(name, CancellationToken.None).ConfigureAwait(false);
    }
}
