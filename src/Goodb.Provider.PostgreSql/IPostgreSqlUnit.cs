using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// What a session began and has to end: a transaction of the driver, or a savepoint in the one of the application.
/// Disposing it undoes what was not committed.
/// </summary>
internal interface IPostgreSqlUnit : IAsyncDisposable
{
    /// <summary>The transaction of the driver that the statements run in.</summary>
    NpgsqlTransaction Transaction { get; }

    Task CommitAsync(CancellationToken cancellationToken);

    Task RollbackAsync(CancellationToken cancellationToken);
}
