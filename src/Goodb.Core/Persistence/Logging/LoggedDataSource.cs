using System.Diagnostics;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Persistence.Logging;

/// <summary>A data source whose sessions log their statements, and that logs a connection it could not open.</summary>
internal sealed class LoggedDataSource(IDataSource dataSource, SqlLog log) : IDataSource
{
    public ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default) =>
        ObserveAsync(dataSource.OpenAsync, cancellationToken);

    // The settings are not logged.
    public ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<SessionSetting> settings,
        CancellationToken cancellationToken = default
    ) => ObserveAsync(x => dataSource.OpenAsync(settings, x), cancellationToken);

    public ValueTask DisposeAsync() => dataSource.DisposeAsync();

    private async ValueTask<IDbSession> ObserveAsync(
        Func<CancellationToken, ValueTask<IDbSession>> open,
        CancellationToken cancellationToken
    )
    {
        var started = Stopwatch.GetTimestamp();

        try
        {
            var session = await open(cancellationToken).ConfigureAwait(false);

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
