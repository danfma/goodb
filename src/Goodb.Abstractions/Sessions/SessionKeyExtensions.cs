using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Sessions;

/// <summary>
/// Loads an immutable entity by its generated primary key (<see cref="IEntityKey{TEntity}"/>), inferring the entity
/// type from the key type (086). Generated per-entity overloads in the entity's namespace take the concrete key struct
/// without boxing; this generic overload serves cross-namespace and generic callers.
/// </summary>
public static class SessionKeyExtensions
{
    /// <summary>
    /// Loads an immutable entity by primary key. Every call reads the database, so it sees what the session wrote
    /// before it.
    /// </summary>
    /// <typeparam name="TEntity">The entity type, inferred from <paramref name="key"/>.</typeparam>
    /// <param name="session">The session.</param>
    /// <param name="key">The primary-key value.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The entity, or <see langword="null"/> when no row matches.</returns>
    public static ValueTask<TEntity?> GetAsync<TEntity>(
        this ISession session,
        IEntityKey<TEntity> key,
        CancellationToken cancellationToken = default
    )
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(key);

        var binding = EntityBindings.Get<TEntity>();
        var statement = binding.SelectByKey(session.Dialect, key);

        return session.QuerySingleOrDefaultAsync(
            new CompiledQuery<TEntity>(statement, binding.Materialize),
            cancellationToken
        );
    }
}
