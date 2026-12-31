using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The references and the entities that leave before the external entities are declared anew. Keeping or dropping one
/// reads its columns from the key that its target has by then, and the table has those of the key before.
/// </summary>
internal sealed class EarlyDepartures
{
    private readonly SchemaMatch _match;
    private readonly IReadOnlyList<EntityShape> _leaving;
    private readonly IReadOnlyList<EntityPair> _writable;
    private readonly HashSet<QualifiedEntityName> _entities = [];
    private readonly HashSet<(QualifiedEntityName Entity, string Member)> _references = [];

    private EarlyDepartures(
        SchemaMatch match,
        IReadOnlyList<EntityShape> leaving,
        IReadOnlyList<EntityPair> writable
    )
    {
        _match = match;
        _leaving = leaving;
        _writable = writable;
    }

    /// <param name="externals">The entities that are declared whole.</param>
    /// <param name="match">The entities of the migrations and of the project.</param>
    /// <param name="leaving">The entities that leave.</param>
    /// <param name="writable">The other entities whose changes are written now.</param>
    /// <param name="convention">The naming convention.</param>
    public static EarlyDepartures Of(
        IReadOnlyList<EntityShape> externals,
        SchemaMatch match,
        IReadOnlyList<EntityShape> leaving,
        IReadOnlyList<EntityPair> writable,
        NamingConvention convention
    )
    {
        var departures = new EarlyDepartures(match, leaving, writable);

        if (externals.Count == 0)
        {
            return departures;
        }

        foreach (var pair in writable)
        {
            var after = LaterTargets.Of(pair, externals);

            departures._references.UnionWith(
                pair.Difference.GoneMembers.Where(x =>
                        CanLeaveEarly(pair, x) && HasOtherColumns(pair.Source, x, after, convention)
                    )
                    .Select(x => (pair.QualifiedName, x.Name))
            );
        }

        foreach (var entity in leaving)
        {
            var after = LaterTargets.Of(entity, externals);

            if (
                entity.Members.Any(x =>
                    x.IsReference && HasOtherColumns(entity, x, after, convention)
                )
            )
            {
                departures.TryAddWithReferrers(entity);
            }
        }

        return departures;
    }

    public bool Has(EntityShape entity) => _entities.Contains(entity.QualifiedName);

    public bool Has(EntityPair pair, string member) =>
        _references.Contains((pair.QualifiedName, member));

    /// <summary>Whether a reference of that entity, which stays, leaves so.</summary>
    public bool IsLeftBySomeOf(EntityPair pair) =>
        _references.Any(x => x.Entity == pair.QualifiedName);

    // What refers to an entity leaves before it. Where something goes on referring to it until later, it waits too.
    private void TryAddWithReferrers(EntityShape entity)
    {
        var entities = new HashSet<QualifiedEntityName>();
        var references = new List<(QualifiedEntityName, string)>();
        var reached = new Stack<EntityShape>([entity]);

        while (reached.TryPop(out var next))
        {
            if (!entities.Add(next.QualifiedName))
            {
                continue;
            }

            foreach (var referrer in _leaving.Where(x => x.RefersTo(next.QualifiedName)))
            {
                reached.Push(referrer);
            }

            foreach (var pair in _match.Pairs.Where(x => x.Source.RefersTo(next.QualifiedName)))
            {
                var members = pair
                    .Source.Members.Where(x =>
                        x.IsReference && pair.Source.TargetOf(x) == next.QualifiedName
                    )
                    .ToList();

                if (!_writable.Contains(pair) || !members.All(x => CanLeaveEarly(pair, x)))
                {
                    return;
                }

                references.AddRange(members.Select(x => (pair.QualifiedName, x.Name)));
            }
        }

        _entities.UnionWith(entities);
        _references.UnionWith(references);
    }

    // A kept entity is not there yet, a member of the primary key stays until the 'declare' has removed that key, and one
    // that a policy reads does not leave.
    private static bool CanLeaveEarly(EntityPair pair, MemberShape member) =>
        member.IsReference
        && !pair.IsRestored
        && pair.Target.Member(member.Name) is null
        && !pair.Source.Key.Contains(member.Name)
        && !PolicyLines.Between(pair.Source.Model, pair.Target.Model).Holds(member.Name);

    private static bool HasOtherColumns(
        EntityShape entity,
        MemberShape reference,
        ReferenceTargets after,
        NamingConvention convention
    )
    {
        var toOne = EntityColumns.ToOne(entity.Model).First(x => x.Name == reference.Name);

        // The key may also lose a part that the 'by (…)' of the reference says.
        return after.SharedProblemOf(entity.Model, toOne, convention) is not null
            || !ColumnsWith(entity.Targets).SequenceEqual(ColumnsWith(after));

        IEnumerable<(string, StoredType, TypeSize?)> ColumnsWith(ReferenceTargets targets) =>
            targets
                .ColumnsOf(entity.Model, toOne, convention)
                .Select(x => (x.Column, x.Stored, x.Size));
    }
}
