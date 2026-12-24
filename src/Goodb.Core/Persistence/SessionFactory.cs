using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;

namespace Goodb.Core.Persistence;

/// <summary>Opens <see cref="ISession"/> instances (each over its own provider connection).</summary>
public sealed class SessionFactory(IDataSource dataSource) : ISessionFactory
{
    /// <inheritdoc/>
    public async ValueTask<ISession> OpenSessionAsync(CancellationToken cancellationToken = default)
    {
        var dbSession = await dataSource.OpenAsync(cancellationToken).ConfigureAwait(false);
        return new Session(dbSession);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
