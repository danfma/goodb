using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Planning.Blocking;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// An external entity is declared anew before every <c>declare</c>, and what leaves reads the key that it had. What cannot
/// leave before it needs a migration of its own, and the new key the next one.
/// </summary>
internal static class HeldExternalKeys
{
    /// <returns>Each external entity whose new key has to wait, with what it waits for as a message says it.</returns>
    public static IReadOnlyList<(EntityShape External, string WaitsFor)> Of(
        SchemaMatch match,
        Blockage blockage,
        NamingConvention convention
    )
    {
        var externals = ExternalEntityStatements.Of(match, blockage).Select(x => x.Entity).ToList();

        if (externals.Count == 0)
        {
            return [];
        }

        var leaving = KeepOrder.Of(match, blockage);

        var writable = blockage.WritableOf(match).ToList();
        var departures = EarlyDepartures.Of(externals, match, leaving, writable, convention);

        var late = DepartingMembers(writable, departures)
            .Concat(DepartingEntities(leaving, departures))
            .ToList();

        return
        [
            .. late.SelectMany(
                departure =>
                    externals.Where(x =>
                        !departure.CanFollow(departure.TargetsWith(x), convention)
                    ),
                (departure, external) => (external, departure.Said)
            ),
        ];
    }

    // What a policy holds is not taken away yet.
    private static IEnumerable<Departure> DepartingMembers(
        IEnumerable<EntityPair> writable,
        EarlyDepartures departures
    ) =>
        from pair in writable
        let policies = PolicyLines.Between(pair.Source.Model, pair.Target.Model)
        from member in pair.Difference.GoneMembers
        where
            member.IsReference && !departures.Has(pair, member.Name) && !policies.Holds(member.Name)
        select new Departure(
            pair.Source,
            member,
            $"`{pair.Name}.{member.Name}`",
            x => LaterTargets.Of(pair, [x])
        )
        {
            IsRestored = pair.IsRestored,
        };

    private static IEnumerable<Departure> DepartingEntities(
        IEnumerable<EntityShape> leaving,
        EarlyDepartures departures
    ) =>
        from entity in leaving
        where !entity.Model.IsExternal && !departures.Has(entity)
        from member in entity.Members
        where member.IsReference
        select new Departure(entity, member, $"`{entity.Name}`", x => LaterTargets.Of(entity, [x]));

    /// <summary>A reference that goes after the external entities are declared.</summary>
    /// <param name="Entity">The entity that has it.</param>
    /// <param name="Reference">The reference.</param>
    /// <param name="Said">What leaves, as the message says it.</param>
    /// <param name="TargetsWith">What the entity reaches once one external entity is declared.</param>
    private sealed record Departure(
        EntityShape Entity,
        MemberShape Reference,
        string Said,
        System.Func<EntityShape, ReferenceTargets> TargetsWith
    )
    {
        /// <summary>Whether it comes back first, which gives its columns the types of the key.</summary>
        public bool IsRestored { get; init; }

        /// <summary>Whether it can leave once it reaches those targets.</summary>
        public bool CanFollow(ReferenceTargets after, NamingConvention convention) =>
            IsRestored
                ? after.HoldColumnsOf(Entity, Reference, convention)
                : !after.ChangeColumnsOf(Entity, Reference, convention);
    }
}
