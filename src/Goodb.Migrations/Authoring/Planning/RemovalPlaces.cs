using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>Where in the migration a removal stands, or what lets go of a reference.</summary>
internal enum RemovalPlace
{
    /// <summary>In the block of its entity, before the other changes of it.</summary>
    OwnBlock,

    /// <summary>At the start of the <c>declare</c>, before a key changes.</summary>
    AheadOfKeys,

    /// <summary>
    /// With the removal of the primary key of its entity, which holds it: after what reads that key, and before the key of
    /// a target changes.
    /// </summary>
    WithOwnKey,

    /// <summary>Before the external entities are declared anew, which comes before every <c>declare</c>.</summary>
    AheadOfExternals,
}

/// <summary>
/// Where the removals of one entity stand. One may say a derived name, which is made of the columns of the references, and
/// keeping a reference reads those columns: it stands before the first statement that gives them others.
/// </summary>
internal sealed class RemovalPlaces
{
    private readonly EntityPair _pair;
    private readonly NamingConvention _convention;
    private readonly EarlyDepartures _departures;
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
    /// <param name="departures">What leaves before the external entities are declared.</param>
    /// <param name="convention">The naming convention.</param>
    public RemovalPlaces(
        EntityPair pair,
        IReadOnlyList<EntityShape> externals,
        IReadOnlyList<EntityShape> declaredBefore,
        IReadOnlyList<EntityShape> declared,
        EarlyDepartures departures,
        NamingConvention convention
    )
    {
        _pair = pair;
        _convention = convention;
        _departures = departures;
        _given = pair.Source.Targets;
        _afterExternals = LaterTargets.Of(pair, externals);
        _atDeclared = LaterTargets.Of(pair, [.. externals, .. declaredBefore]);
        _afterDeclare = LaterTargets.Of(pair, [.. externals, .. declared]);
        _withoutOwnKey = WithoutKeyOf(pair);
    }

    /// <param name="namesWith">
    /// The names that the removal finds it by, given what the references of the entity reach; the same whatever they reach
    /// for what is found by a name of its own, or by its members.
    /// </param>
    /// <param name="isDeclared">Whether it has to do with what the <c>declare</c> changes, and else stands after it.</param>
    /// <param name="isSql">Whether SQL says it, which does not tell what columns it reads (061).</param>
    /// <param name="losesOwnKey">Whether 'remove primary' stands before it in the block of the entity.</param>
    /// <param name="mayChangeMeanwhile">Whether a state between two statements may give it another name.</param>
    public RemovalPlace Of(
        Func<ReferenceTargets, IEnumerable<string?>> namesWith,
        bool isDeclared,
        bool isSql,
        bool losesOwnKey = false,
        bool mayChangeMeanwhile = false
    )
    {
        // No column goes before what may read it.
        if (isSql && _departures.IsLeftBySomeOf(_pair))
        {
            return RemovalPlace.AheadOfExternals;
        }

        var names = namesWith(_given).ToList();

        // A kept entity is not there to be altered until it is restored, which is after the external ones.
        if (!_pair.IsRestored && !IsKnownAsWith(_afterExternals))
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

    /// <summary>Where the 'keep' of a member stands, or its 'drop'.</summary>
    /// <param name="member">The member.</param>
    /// <param name="isDeclared">Whether only <c>declare</c> can say it.</param>
    /// <param name="losesTarget">Whether what it refers to leaves too.</param>
    public RemovalPlace OfKeeping(MemberShape member, bool isDeclared, bool losesTarget) =>
        _departures.Has(_pair, member.Name) ? RemovalPlace.AheadOfExternals
        : !isDeclared || !member.IsReference ? RemovalPlace.OwnBlock
        : !_pair.Source.Key.Contains(member.Name) || HasNoPlace(member) ? RemovalPlace.AheadOfKeys
        : losesTarget || _afterDeclare.ChangeColumnsOf(_pair.Source, member, _convention)
            ? RemovalPlace.WithOwnKey
        : RemovalPlace.OwnBlock;

    // One in the key that leaves over the new key of an external entity is right nowhere in one migration. It stays ahead
    // of the key, where the replay refuses it.
    private bool HasNoPlace(MemberShape member) =>
        _afterExternals.ChangeColumnsOf(_pair.Source, member, _convention);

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
}
