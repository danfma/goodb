using System.Diagnostics;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Persistence.Logging;

/// <summary>A data source whose sessions log their statements, and that logs a connection it could not open.</summary>
internal sealed class LoggedDataSource(IDataSource dataSource, SqlLog log) : IDataSource
{
    public ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default) =>
        OpenLoggedAsync(settings: null, cancellationToken);

    // The settings are not logged.
    public ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<SessionSetting> settings,
        CancellationToken cancellationToken = default
    ) => OpenLoggedAsync(settings, cancellationToken);

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();

    private async ValueTask<IDbSession> OpenLoggedAsync(
        IReadOnlyList<SessionSetting>? settings,
        CancellationToken cancellationToken
    )
    {
        var started = Stopwatch.GetTimestamp();

        try
        {
            var opening = settings is null
                ? dataSource.OpenAsync(cancellationToken)
                : dataSource.OpenAsync(settings, cancellationToken);

            var session = await opening.ConfigureAwait(false);

            return new LoggedSession(session, log);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var elapsed = SqlLog.Elapsed(started);
            SqlLogMessages.ConnectionCancelled(log.Logger, elapsed);

            throw;
        }
        catch (Exception exception)
        {
            var elapsed = SqlLog.Elapsed(started);
            SqlLogMessages.ConnectionFailed(log.Logger, exception, elapsed);

            throw;
        }
    }
}
