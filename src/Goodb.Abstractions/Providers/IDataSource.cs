namespace Goodb.Abstractions.Providers;

/// <summary>Driver port: opens provider sessions (one connection each).</summary>
public interface IDataSource : IAsyncDisposable
{
    /// <summary>Opens a new provider session.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An open <see cref="IDbSession"/>.</returns>
    ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a provider session that gives the database these settings with everything it sends (041).
    /// </summary>
    /// <param name="settings">The settings, at least one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An open <see cref="IDbSession"/>.</returns>
    ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<Sessions.SessionSetting> settings,
        CancellationToken cancellationToken = default
    ) => throw new NotSupportedException("This provider holds no session values.");
}
