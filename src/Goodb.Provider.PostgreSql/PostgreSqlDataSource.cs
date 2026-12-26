using Goodb.Abstractions.Providers;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>An <see cref="IDataSource"/> over an AOT-safe <see cref="NpgsqlDataSource"/> (slim builder).</summary>
/// <param name="dataSource">The data source of the driver.</param>
/// <param name="namesTimeLimit">Whether the connection string says how long a statement may take.</param>
internal sealed class PostgreSqlDataSource(NpgsqlDataSource dataSource, bool namesTimeLimit)
    : IDataSource
{
    public async ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = await dataSource
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);

        return new PostgreSqlSession(connection, namesTimeLimit);
    }

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
