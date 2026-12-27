using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>A transaction that the session began.</summary>
internal sealed class OwnTransaction(NpgsqlTransaction transaction) : IPostgreSqlUnit
{
    public NpgsqlTransaction Transaction => transaction;

    public Task CommitAsync(CancellationToken cancellationToken) =>
        transaction.CommitAsync(cancellationToken);

    public Task RollbackAsync(CancellationToken cancellationToken) =>
        transaction.RollbackAsync(cancellationToken);

    // The driver rolls back what is still active.
    public ValueTask DisposeAsync() => transaction.DisposeAsync();
}
