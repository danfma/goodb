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
        return new Session(dbSession, HeldValues.None);
    }

    /// <inheritdoc/>
    public ValueTask<ISession> OpenSessionAsync(
        ISessionValues values,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(values);

        return OpenSessionAsync([values], cancellationToken);
    }

    /// <inheritdoc/>
    public async ValueTask<ISession> OpenSessionAsync(
        IReadOnlyList<ISessionValues> values,
        CancellationToken cancellationToken = default
    )
    {
        var held = HeldValues.Of(values);

        var dbSession = await dataSource
            .OpenAsync(held.Settings, cancellationToken)
            .ConfigureAwait(false);

        return new Session(dbSession, held);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => dataSource.DisposeAsync();
}
