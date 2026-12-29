namespace Goodb.Abstractions.Entities;

/// <summary>
/// Implemented by every generated primary-key value type (<c>&lt;Entity&gt;Key</c>) so that
/// <see cref="Goodb.Abstractions.Sessions.SessionKeyExtensions.GetAsync{TEntity}"/> infers the entity type from the
/// key type (086).
/// </summary>
/// <typeparam name="TEntity">The entity identified by this key.</typeparam>
public interface IEntityKey<TEntity>
    where TEntity : class;
