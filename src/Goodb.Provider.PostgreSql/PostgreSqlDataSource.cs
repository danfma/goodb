using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>An <see cref="IDataSource"/> over an AOT-safe <see cref="NpgsqlDataSource"/>.</summary>
/// <param name="dataSource">The data source of the driver.</param>
/// <param name="namesTimeLimit">Whether the connection string says how long a statement may take.</param>
/// <param name="ownsDataSource">Whether it is disposed with this one.</param>
/// <param name="policies">The check of the policies, one for the data source so that each table is asked about once.</param>
/// <param name="arrays">What the first session asks of a driver that the application configured; null for one of Goodb.</param>
internal sealed class PostgreSqlDataSource(
    NpgsqlDataSource dataSource,
    bool namesTimeLimit,
    bool ownsDataSource,
    PolicyCheck policies,
    ArraySupport? arrays = null
) : IDataSource
{
    public ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default) =>
        OpenAsync([], cancellationToken);

    public async ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<SessionSetting> settings,
        CancellationToken cancellationToken = default
    )
    {
        var connection = await dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);

        if (arrays is { IsConfirmed: false })
        {
            await RequireArraysAsync(arrays, connection, cancellationToken).ConfigureAwait(false);
        }

        return new PostgreSqlSession(connection, namesTimeLimit, [.. settings], policies);
    }

    public ValueTask DisposeAsync() =>
        ownsDataSource ? dataSource.DisposeAsync() : ValueTask.CompletedTask;

    // A connection that gets no session goes back to the pool.
    private static async ValueTask RequireArraysAsync(
        ArraySupport arrays,
        NpgsqlConnection connection,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await arrays.RequireAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
