namespace Goodb.Abstractions.Sessions;

/// <summary>Opens <see cref="ISession"/> instances against a configured provider.</summary>
public interface ISessionFactory : IAsyncDisposable
{
    /// <summary>Opens a new session. No transaction is begun until the session is asked for one.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An open session.</returns>
    ValueTask<ISession> OpenSessionAsync(CancellationToken cancellationToken = default);

    /// <summary>Opens a session that holds the values of one module for as long as it lives (041).</summary>
    /// <param name="values">The values.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An open session.</returns>
    ValueTask<ISession> OpenSessionAsync(
        ISessionValues values,
        CancellationToken cancellationToken = default
    ) => OpenSessionAsync([values], cancellationToken);

    /// <summary>Opens a session that holds the values of several modules (041).</summary>
    /// <param name="values">The values, one record per module.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An open session.</returns>
    ValueTask<ISession> OpenSessionAsync(
        IReadOnlyList<ISessionValues> values,
        CancellationToken cancellationToken = default
    ) => throw new NotSupportedException("This session factory holds no session values.");
}
