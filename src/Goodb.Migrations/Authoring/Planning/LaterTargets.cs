using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>What the references of an entity reach once other entities are as the project declares them.</summary>
internal static class LaterTargets
{
    /// <param name="pair">The entity that has the references.</param>
    /// <param name="changed">The entities that are as the project declares them by then.</param>
    public static ReferenceTargets Of(EntityPair pair, IReadOnlyList<EntityShape> changed) =>
        Of(pair.Source, changed, pair.Target.Targets.Entities);

    /// <summary>The same of an entity that leaves.</summary>
    public static ReferenceTargets Of(EntityShape leaving, IReadOnlyList<EntityShape> changed) =>
        Of(leaving, changed, [.. changed.Select(x => x.Model)]);

    private static ReferenceTargets Of(
        EntityShape entity,
        IReadOnlyList<EntityShape> changed,
        IReadOnlyList<EntityModel> declared
    )
    {
        if (changed.Count == 0)
        {
            return entity.Targets;
        }

        var models = changed.ToDictionary(x => x.QualifiedName, x => x.Model);
        var given = entity.Targets.Entities;
        var known = given.Select(NameOf).ToHashSet();

        // A key that changed may refer to an entity that is new, or to one that this module did not reach before and may not
        // reach now, so those that the changed ones reach come with them.
        return ReferenceTargets.Of([
            .. given.Select(x => models.GetValueOrDefault(NameOf(x), x)),
            .. declared
                .Concat(changed.SelectMany(x => x.Targets.Entities))
                .DistinctBy(NameOf)
                .Where(x => !known.Contains(NameOf(x))),
        ]);

        QualifiedEntityName NameOf(EntityModel other) =>
            QualifiedEntityName.From(other.Module ?? entity.Module, other.Name);
    }
}
