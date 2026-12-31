using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration;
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

    /// <summary>Before the external entities are declared anew, which comes before every <c>declare</c>.</summary>
    AheadOfExternals,
}

/// <summary>
/// Where the removals of one entity stand. A removal may say a derived name, which is made of the columns of the
/// references: it stands before the first statement that gives them others.
/// </summary>
internal sealed class RemovalPlaces
{
    private readonly bool _isRestored;
    private readonly ReferenceTargets _given;
    private readonly ReferenceTargets _afterExternals;
    private readonly ReferenceTargets _atDeclared;
    private readonly ReferenceTargets _afterDeclare;
    private readonly ReferenceTargets _withoutOwnKey;

    /// <param name="pair">The entity.</param>
    /// <param name="externals">The external entities that are declared anew.</param>
    /// <param name="declaredBefore">
    /// Those that the <c>declare</c> changes before this one; all of them where it does not change this one.
    /// </param>
    /// <param name="declared">All those that it changes.</param>
    public RemovalPlaces(
        EntityPair pair,
        IReadOnlyList<EntityShape> externals,
        IReadOnlyList<EntityShape> declaredBefore,
        IReadOnlyList<EntityShape> declared
    )
    {
        _isRestored = pair.IsRestored;
        _given = pair.Source.Targets;
        _afterExternals = After(pair, externals);
        _atDeclared = After(pair, [.. externals, .. declaredBefore]);
        _afterDeclare = After(pair, [.. externals, .. declared]);
        _withoutOwnKey = WithoutKeyOf(pair);
    }

    /// <param name="namesWith">
    /// The names that the removal finds it by, given what the references of the entity reach; the same whatever they reach
    /// for what is found by a name of its own, or by its members.
    /// </param>
    /// <param name="isDeclared">Whether it has to do with what the <c>declare</c> changes, and else stands after it.</param>
    /// <param name="losesOwnKey">Whether 'remove primary' stands before it in the block of the entity.</param>
    /// <param name="mayChangeMeanwhile">Whether a state between two statements may give it another name.</param>
    public RemovalPlace Of(
        Func<ReferenceTargets, IEnumerable<string?>> namesWith,
        bool isDeclared,
        bool losesOwnKey = false,
        bool mayChangeMeanwhile = false
    )
    {
        var names = namesWith(_given).ToList();

        // A kept entity is not there to be altered until it is restored, which is after the external ones.
        if (!_isRestored && !IsKnownAsWith(_afterExternals))
        {
            return RemovalPlace.AheadOfExternals;
        }

        var isAhead =
            isDeclared && mayChangeMeanwhile
            || losesOwnKey && !IsKnownAsWith(_withoutOwnKey)
            || !IsKnownAsWith(isDeclared ? _atDeclared : _afterDeclare);

        return isAhead ? RemovalPlace.AheadOfKeys : RemovalPlace.OwnBlock;

        bool IsKnownAsWith(ReferenceTargets targets) => names.SequenceEqual(namesWith(targets));
    }

    // A reference to the entity itself has no column of a key that 'remove primary' took away.
    private static ReferenceTargets WithoutKeyOf(EntityPair pair) =>
        ReferenceTargets.Of([
            .. pair.Source.Targets.Entities.Select(x =>
                QualifiedEntityName.From(x.Module ?? pair.Module, x.Name)
                == QualifiedEntityName.From(pair.Source.Module, pair.Source.Name)
                    ? x with
                    {
                        Constraints = new EquatableArray<ConstraintModel>([
                            .. x.Constraints.Where(y => y.Kind != ConstraintKind.Primary),
                        ]),
                    }
                    : x
            ),
        ]);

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
