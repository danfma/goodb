using Goodb.Abstractions.Providers;

namespace Goodb.Core.Persistence.Logging;

/// <summary>A data source whose sessions log their statements.</summary>
internal sealed class LoggedDataSource(IDataSource dataSource, SqlLog log) : IDataSource
{
    public async ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default)
    {
        var session = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);

        return new LoggedSession(session, log);
    }

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
