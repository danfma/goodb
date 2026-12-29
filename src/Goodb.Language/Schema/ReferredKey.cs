using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Whether a reference refers by the primary key of its target or by another one (086), and what is said where a
/// <c>with</c> binding that holds that primary key is given to, or compared with, one that refers by another.
/// </summary>
internal static class ReferredKey
{
    /// <summary>
    /// Whether the columns of <paramref name="reference"/> hold the primary key of <paramref name="target"/>: each part
    /// of it is referred to, and nothing beside it is held in a column of the reference.
    /// </summary>
    public static bool IsPrimary(
        ReferenceModel reference,
        CatalogEntity target,
        IReadOnlyList<ReferenceColumn> all,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        if (!reference.HasExplicitKey)
        {
            return true;
        }

        var primary = entities.KeyOf(target, convention).Columns;

        return primary.Count > 0
            && primary.All(k => all.Any(c => c.Referenced == k.Column))
            && all.Own().All(c => primary.Any(k => k.Column == c.Referenced));
    }

    /// <summary>
    /// Why <paramref name="reference"/> of <paramref name="owner"/> takes no primary key of
    /// <paramref name="held"/> from a binding, or null when it does or when the binding holds none.
    /// </summary>
    /// <param name="owner">The entity that declares the reference.</param>
    /// <param name="reference">The reference that is assigned or compared.</param>
    /// <param name="binding">The name of the binding.</param>
    /// <param name="held">The entity whose primary key the binding holds, or null.</param>
    /// <param name="alias">The alias of the row of the command that is bound.</param>
    /// <param name="entities">The entities of every module.</param>
    /// <param name="convention">The naming convention.</param>
    public static string? PrimaryKeyRefusal(
        CatalogEntity owner,
        ReferenceModel reference,
        string binding,
        CatalogEntity? held,
        string alias,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        if (held is null || entities.Target(owner, reference) != held)
        {
            return null;
        }

        var all = entities.ColumnsOf(owner, reference, convention);

        if (IsPrimary(reference, held, all, entities, convention))
        {
            return null;
        }

        var parts = string.Join(", ", reference.KeyParts.Select(x => x.Part));
        var taken = reference.KeyParts.FirstOrDefault(x => !x.IsShared) ?? reference.KeyParts[0];

        return $"the binding '{binding}' holds the primary key of '{held.Model.Name}', and '{reference.Name}' refers "
            + $"by '{parts}'; take the part from the command, 'returning {alias}.{taken.Part}'";
    }

    /// <summary>
    /// The names alone that may be the value of <paramref name="expression"/>: itself, or what '??' and '? :' choose.
    /// </summary>
    public static IEnumerable<NameExpression> NamesGiven(Expression? expression) =>
        expression?.Unwrapped switch
        {
            NameExpression { Segments.Count: 1 } name => [name],
            CoalesceExpression x => NamesGiven(x.Left).Concat(NamesGiven(x.Right)),
            ChoiceExpression x => NamesGiven(x.Then).Concat(NamesGiven(x.Otherwise)),
            _ => [],
        };
}
