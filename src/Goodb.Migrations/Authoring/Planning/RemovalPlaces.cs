using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>Where in the migration a removal stands.</summary>
internal enum RemovalPlace
{
    /// <summary>In the block of its entity, before the other changes of it.</summary>
    OwnBlock,

    /// <summary>At the start of the <c>declare</c>, before a key changes.</summary>
    AheadOfKeys,
}

/// <summary>
/// Where the removals of one entity stand. A removal may say a derived name, which is made of the columns of the
/// references: it stands before the first statement that gives them others.
/// </summary>
internal sealed class RemovalPlaces
{
    private readonly ReferenceTargets _given;
    private readonly ReferenceTargets _atDeclared;

    /// <param name="pair">The entity.</param>
    /// <param name="declaredBefore">Those that the <c>declare</c> changes before this one.</param>
    public RemovalPlaces(EntityPair pair, IReadOnlyList<EntityShape> declaredBefore)
    {
        _given = pair.Source.Targets;
        _atDeclared = After(pair, declaredBefore);
    }

    /// <param name="namesWith">
    /// The names that the removal finds it by, given what the references of the entity reach; the same whatever they reach
    /// for what is found by a name of its own, or by its members.
    /// </param>
    /// <param name="isDeclared">Whether only <c>declare</c> can say the removal.</param>
    /// <param name="mayChangeMeanwhile">Whether a state between two statements may give it another name.</param>
    public RemovalPlace Of(
        Func<ReferenceTargets, IEnumerable<string?>> namesWith,
        bool isDeclared,
        bool mayChangeMeanwhile = false
    )
    {
        var names = namesWith(_given).ToList();

        var isAhead = isDeclared && (mayChangeMeanwhile || !IsKnownAsWith(_atDeclared));

        return isAhead ? RemovalPlace.AheadOfKeys : RemovalPlace.OwnBlock;

        bool IsKnownAsWith(ReferenceTargets targets) => names.SequenceEqual(namesWith(targets));
    }

    // What the references reach once those entities are as the project declares them.
    private static ReferenceTargets After(EntityPair pair, IReadOnlyList<EntityShape> changed)
    {
        if (changed.Count == 0)
        {
            return pair.Source.Targets;
        }

        var models = changed.ToDictionary(x => x.QualifiedName, x => x.Model);
        var given = pair.Source.Targets.Entities;
        var known = given.Select(NameOf).ToHashSet();

        // A key that changed may refer to an entity that is new.
        return ReferenceTargets.Of([
            .. given.Select(x => models.GetValueOrDefault(NameOf(x), x)),
            .. pair.Target.Targets.Entities.Where(x => !known.Contains(NameOf(x))),
        ]);

        QualifiedEntityName NameOf(EntityModel entity) =>
            QualifiedEntityName.From(entity.Module ?? pair.Module, entity.Name);
    }
}
