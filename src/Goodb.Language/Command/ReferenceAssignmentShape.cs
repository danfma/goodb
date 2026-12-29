using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Classifies how a to-one reference is written in a mutation assignment: whether it matches the target's composite
/// primary key, has no own columns (all-shared), or spans multiple own columns over an alternate key (086).
/// </summary>
internal static class ReferenceAssignmentShape
{
    /// <summary>
    /// Whether <paramref name="reference"/> refers to <paramref name="target"/> by its composite primary key (the
    /// shape that takes a composite key value in assignments).
    /// </summary>
    public static bool MatchesCompositePrimaryKey(
        ReferenceModel reference,
        CatalogEntity target,
        IReadOnlyList<ReferenceColumn> all,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        if (!target.HasCompositeKey)
        {
            return false;
        }

        if (!reference.HasExplicitKey)
        {
            return true;
        }

        var pk = entities.KeyOf(target, convention).Columns;
        var own = all.Own();

        return pk.Count > 0
            && pk.All(k => all.Any(c => c.Referenced == k.Column))
            && own.All(c => pk.Any(k => k.Column == c.Referenced));
    }

    /// <summary>
    /// Whether <paramref name="reference"/> owns no column of its own on <paramref name="root"/> (either all parts
    /// are explicitly <c>shared</c>, or every column is covered by a shared reference part).
    /// </summary>
    public static bool HasNoOwnColumns(
        CatalogEntity root,
        ReferenceModel reference,
        EntityCatalog entities,
        NamingConvention convention
    ) =>
        reference.IsAllShared
        || (
            entities.Target(root, reference) is not null
            && entities.ColumnsOf(root, reference, convention).Own().Count == 0
        );

    /// <summary>
    /// Returns the diagnostic message when <paramref name="column"/> names a reference on <paramref name="root"/> that
    /// cannot be assigned as a single value (all-shared reference with no own column, or multi-column alternate key);
    /// null otherwise (086).
    /// </summary>
    public static string? UnwritableProblem(
        CatalogEntity root,
        EntityCatalog entities,
        NamingConvention convention,
        string column
    )
    {
        var reference = root.Model.References.FirstOrDefault(x =>
            x.Kind == ReferenceKind.Ref && x.Name == column
        );

        if (reference is null)
        {
            return null;
        }

        if (reference.IsAllShared)
        {
            return AllSharedMessage(reference.Name);
        }

        if (entities.Target(root, reference) is not { } target)
        {
            return null;
        }

        var all = entities.ColumnsOf(root, reference, convention);
        var own = all.Own();

        if (own.Count == 0)
        {
            return AllSharedMessage(reference.Name);
        }

        if (
            own.Count > 1
            && !MatchesCompositePrimaryKey(reference, target, all, entities, convention)
        )
        {
            return $"'{reference.Name}' has {own.Count} columns of its own over an alternate key; assigning a multi-column alternate key is not supported yet";
        }

        return null;
    }

    private static string AllSharedMessage(string name) =>
        $"'{name}' shares every part of its key and has no column of its own; assign its shared members instead";
}
