using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The sets of members that no two rows of an entity share: the primary key and each unique constraint. An insert can
/// conflict on them, and a map takes its key from them.
/// </summary>
internal static class UniqueKeys
{
    /// <summary>Each key as the names of its members and references, the primary key first.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Of(EntityModel entity)
    {
        var primary = entity.Properties.Where(x => x.IsPrimary).Select(x => x.Name).ToList();

        var keys = new List<IReadOnlyList<string>>();

        if (primary.Count > 0)
        {
            keys.Add(primary);
        }

        keys.AddRange(Declared(entity, ConstraintKind.Primary));

        keys.AddRange(UniquesOf(entity));

        return keys;
    }

    /// <summary>Each unconditional <c>unique</c> constraint of <paramref name="entity"/> (member or <c>rules</c>), in declaration order.</summary>
    public static IEnumerable<IReadOnlyList<string>> UniquesOf(EntityModel entity) =>
        entity
            .Properties.Where(x => x.Constraints.Any(c => c.Kind == ConstraintKind.Unique))
            .Select(x => (IReadOnlyList<string>)[x.Name])
            .Concat(Declared(entity, ConstraintKind.Unique));

    /// <summary>
    /// The columns that <paramref name="members"/> give, by which a key is known: a composite reference gives several,
    /// which may hold those of other members too (040). Null where <paramref name="columnsOf"/> knows none of one.
    /// </summary>
    public static HashSet<string>? Columns(
        IEnumerable<string> members,
        System.Func<string, IEnumerable<string>?> columnsOf
    )
    {
        var columns = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (var member in members)
        {
            if (columnsOf(member) is not { } given)
            {
                return null;
            }

            columns.UnionWith(given);
        }

        return columns;
    }

    private static IEnumerable<IReadOnlyList<string>> Declared(
        EntityModel entity,
        ConstraintKind kind
    ) =>
        entity
            .Constraints.Where(x => x.Kind == kind && x.Targets.Count > 0)
            .Select(x => x.Targets.ToList());
}
