using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Emit;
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

    /// <summary>
    /// Whether a reference has columns of other names or types there than its table has, or a key that lacks a part which
    /// its <c>by (…)</c> says.
    /// </summary>
    /// <param name="after">What the references of the entity reach by then.</param>
    /// <param name="entity">The entity, as the migrations give it.</param>
    /// <param name="reference">The reference.</param>
    /// <param name="convention">The naming convention.</param>
    public static bool ChangeColumnsOf(
        this ReferenceTargets after,
        EntityShape entity,
        MemberShape reference,
        NamingConvention convention
    )
    {
        var toOne = EntityColumns.ToOne(entity.Model).First(x => x.Name == reference.Name);

        return after.SharedProblemOf(entity.Model, toOne, convention) is not null
            || !ColumnsWith(entity.Targets).SequenceEqual(ColumnsWith(after));

        IEnumerable<(string, StoredType, TypeSize?)> ColumnsWith(ReferenceTargets targets) =>
            targets
                .ColumnsOf(entity.Model, toOne, convention)
                .Select(x => (x.Column, x.Stored, x.Size));
    }

    /// <summary>
    /// Whether <c>restore</c> brings the reference back there: the same columns, of types that take the values they have.
    /// </summary>
    /// <param name="after">What the references of the entity reach by then.</param>
    /// <param name="entity">The entity, as it was kept.</param>
    /// <param name="reference">The reference.</param>
    /// <param name="convention">The naming convention.</param>
    public static bool HoldColumnsOf(
        this ReferenceTargets after,
        EntityShape entity,
        MemberShape reference,
        NamingConvention convention
    )
    {
        var toOne = EntityColumns.ToOne(entity.Model).First(x => x.Name == reference.Name);

        return after.SharedProblemOf(entity.Model, toOne, convention) is null
            && ColumnAlteration.AllowsAll(
                entity.Targets.ColumnsOf(entity.Model, toOne, convention),
                after.ColumnsOf(entity.Model, toOne, convention)
            );
    }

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
