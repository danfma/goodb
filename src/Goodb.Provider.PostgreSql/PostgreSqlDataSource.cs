using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>An <see cref="IDataSource"/> over an AOT-safe <see cref="NpgsqlDataSource"/>.</summary>
/// <param name="dataSource">The data source of the driver.</param>
/// <param name="namesTimeLimit">Whether the connection string says how long a statement may take.</param>
/// <param name="ownsDataSource">Whether it is disposed with this one.</param>
/// <param name="options">What is asked of the role and the policies.</param>
internal sealed class PostgreSqlDataSource(
    NpgsqlDataSource dataSource,
    bool namesTimeLimit,
    bool ownsDataSource,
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

        return new PostgreSqlSession(connection, namesTimeLimit, [.. settings], _policies);
    }

    public ValueTask DisposeAsync() =>
        ownsDataSource ? dataSource.DisposeAsync() : ValueTask.CompletedTask;
}
