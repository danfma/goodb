namespace Goodb.Abstractions.Providers;

/// <summary>Driver port: opens provider sessions (one connection each).</summary>
/// <remarks>
/// No member has a default, here or in <see cref="IDbSession"/>: what wraps one and left a member out would change what a
/// session does without saying so.
/// </remarks>
public interface IDataSource : IAsyncDisposable
{
    /// <summary>Opens a new provider session.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An open <see cref="IDbSession"/>.</returns>
    ValueTask<IDbSession> OpenAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a provider session that gives the database these settings with everything it sends (041). A database that has
    /// no settings opens one as without them.
    /// </summary>
    /// <param name="settings">The settings, at least one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An open <see cref="IDbSession"/>.</returns>
    ValueTask<IDbSession> OpenAsync(
        IReadOnlyList<Sessions.SessionSetting> settings,
        CancellationToken cancellationToken = default
    );
}
