using Goodb.Core.Persistence;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// A savepoint: of a transaction of the application, which the session neither commits nor rolls back (051), or inside
/// what the session began (070).
/// </summary>
internal sealed class Savepoint : IPostgreSqlUnit
{
    private readonly CallersConnection? _callers;
    private readonly NpgsqlTransaction _transaction;
    private readonly SavepointName _name;

    private bool _ended;

    private Savepoint(CallersConnection? callers, NpgsqlTransaction transaction, SavepointName name)
    {
        _callers = callers;
        _transaction = transaction;
        _name = name;
    }

    public NpgsqlTransaction Transaction => _transaction;

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        _callers?.ThrowIfUnusable(isReading: false);
        await _transaction.ReleaseAsync(_name, cancellationToken).ConfigureAwait(false);
        _ended = true;
    }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        // The savepoint went with a transaction that the application ended.
        if (_callers is not { HasEnded: true })
        {
            await _transaction.RollbackAsync(_name, cancellationToken).ConfigureAwait(false);
            await _transaction.ReleaseAsync(_name, cancellationToken).ConfigureAwait(false);
        }

        _ended = true;
    }

    // Throws when the savepoint cannot be rolled back to, which makes the session end the whole transaction.
    public async ValueTask DisposeAsync()
    {
        if (!_ended)
        {
            await RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    public static async ValueTask<Savepoint> SetAsync(
        CallersConnection? callers,
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken
    )
    {
        var name = SavepointName.NextOf(connection);
        await transaction.SaveAsync(name, cancellationToken).ConfigureAwait(false);

        return new Savepoint(callers, transaction, name);
    }
}
