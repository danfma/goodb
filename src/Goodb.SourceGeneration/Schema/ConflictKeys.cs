using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The keys of an entity that an insert can conflict on: the primary key and each unique constraint.</summary>
internal static class ConflictKeys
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

        keys.AddRange(
            entity
                .Properties.Where(x => x.Constraints.Any(c => c.Kind == ConstraintKind.Unique))
                .Select(x => new[] { x.Name })
        );

        keys.AddRange(Declared(entity, ConstraintKind.Unique));

        return keys;
    }

    private static IEnumerable<IReadOnlyList<string>> Declared(
        EntityModel entity,
        ConstraintKind kind
    ) =>
        entity
            .Constraints.Where(x => x.Kind == kind && x.Targets.Count > 0)
            .Select(x => x.Targets.ToList());
}
