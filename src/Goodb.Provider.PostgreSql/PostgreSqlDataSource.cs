using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>An <see cref="IDataSource"/> over an AOT-safe <see cref="NpgsqlDataSource"/> (slim builder).</summary>
internal sealed class PostgreSqlDataSource(
    NpgsqlDataSource dataSource,
    PostgreSqlPolicyOptions options
) : IDataSource
{
    // Of the data source, so that each table is asked about once.
    private readonly PolicyCheck _policies = new(options);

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

        return new PostgreSqlSession(connection, [.. settings], _policies);
    }

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
