using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Persistence.Logging;

/// <summary>A data source whose sessions log their statements.</summary>
internal sealed class LoggedDataSource(IDataSource dataSource, SqlLog log) : IDataSource
{
    public async ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default)
    {
        var session = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);

        return new LoggedSession(session, log);
    }

    // Forwarded, though the interface has a default: that one would refuse the values. They are not logged.
    public async ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<SessionSetting> settings,
        CancellationToken cancellationToken = default
    )
    {
        var session = await dataSource.OpenAsync(settings, cancellationToken).ConfigureAwait(false);

        return new LoggedSession(session, log);
    }

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
