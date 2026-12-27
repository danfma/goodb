using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>A savepoint in a transaction of the application, which the session neither commits nor rolls back.</summary>
internal sealed class Savepoint : IPostgreSqlUnit
{
    private const string Name = "goodb_unit";

    private readonly CallersConnection _callers;
    private readonly NpgsqlTransaction _transaction;

    private bool _ended;

    private Savepoint(CallersConnection callers, NpgsqlTransaction transaction)
    {
        _callers = callers;
        _transaction = transaction;
    }

    public NpgsqlTransaction Transaction => _transaction;

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        _callers.ThrowIfUnusable(isReading: false);
        await _transaction.ReleaseAsync(Name, cancellationToken).ConfigureAwait(false);
        _ended = true;
    }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        // The savepoint went with a transaction that the application ended.
        if (!_callers.HasEnded)
        {
            await _transaction.RollbackAsync(Name, cancellationToken).ConfigureAwait(false);
            await _transaction.ReleaseAsync(Name, cancellationToken).ConfigureAwait(false);
        }

        _ended = true;
    }

    // Throws while the connection takes no rollback: the session then keeps the savepoint to try again.
    public async ValueTask DisposeAsync()
    {
        if (!_ended)
        {
            await RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    public static async ValueTask<Savepoint> SetAsync(
        CallersConnection callers,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken
    )
    {
        await transaction.SaveAsync(Name, cancellationToken).ConfigureAwait(false);

        return new Savepoint(callers, transaction);
    }
}
