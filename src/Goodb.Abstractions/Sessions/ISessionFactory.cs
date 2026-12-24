namespace Goodb.Abstractions.Sessions;

/// <summary>Opens <see cref="ISession"/> instances against a configured provider.</summary>
public interface ISessionFactory : IAsyncDisposable
{
    /// <summary>Opens a new session. No transaction is begun until the session is asked for one.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>An open session.</returns>
    ValueTask<ISession> OpenSessionAsync(CancellationToken cancellationToken = default);
}
