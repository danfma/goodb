using System.Collections.Generic;

namespace Goodb.Abstractions.Entities;

/// <summary>
/// Registry of generated <see cref="IEntityBinding{TEntity}"/> instances. Each consuming assembly's
/// generated code registers its bindings here from a <c>[ModuleInitializer]</c> (runs before
/// <c>Main</c>), so the session resolves them without reflection (research §10).
/// </summary>
public static class EntityBindings
{
    private static readonly Dictionary<System.Type, object> Bindings = [];
    private static readonly List<IEntityBinding> CollectionTables = [];
    private static readonly List<IViewBinding> RegisteredViews = [];

    /// <summary>Registers the binding for <typeparamref name="TEntity"/> (called from generated code).</summary>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <param name="binding">The generated binding.</param>
    public static void Register<TEntity>(IEntityBinding<TEntity> binding)
        where TEntity : class => Bindings[typeof(TEntity)] = binding;

    /// <summary>
    /// Registers the table of a collection that has one of its own, which is the table of no entity type (called from
    /// generated code).
    /// </summary>
    /// <param name="table">What creates the table.</param>
    public static void RegisterTable(IEntityBinding table) => CollectionTables.Add(table);

    /// <summary>Registers what creates a view of the schema (called from generated code).</summary>
    /// <param name="view">What creates the view.</param>
    public static void RegisterView(IViewBinding view) => RegisteredViews.Add(view);

    /// <summary>Resolves the binding for <typeparamref name="TEntity"/>.</summary>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <returns>The registered binding.</returns>
    /// <exception cref="InvalidOperationException">No binding is registered for the type.</exception>
    public static IEntityBinding<TEntity> Get<TEntity>()
        where TEntity : class =>
        Bindings.TryGetValue(typeof(TEntity), out var binding)
            ? (IEntityBinding<TEntity>)binding
            : throw new InvalidOperationException(
                $"No Goodb entity binding registered for '{typeof(TEntity)}'. Ensure its schema is compiled by the generator."
            );

    /// <summary>All registered bindings (used to apply the generated schema, FR-020).</summary>
    /// <returns>Every registered entity binding, followed by those of the tables of collections.</returns>
    public static IReadOnlyCollection<IEntityBinding> All()
    {
        var all = new List<IEntityBinding>(Bindings.Count + CollectionTables.Count);
        foreach (var binding in Bindings.Values)
        {
            all.Add((IEntityBinding)binding);
        }

        all.AddRange(CollectionTables);

        return all;
    }

    /// <summary>All registered views, in no order: each says which others it reads.</summary>
    /// <returns>Every registered view.</returns>
    public static IReadOnlyCollection<IViewBinding> Views() => [.. RegisteredViews];
}
