using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>Which of the entities that left the project are kept, and in which order.</summary>
internal static class KeepOrder
{
    /// <summary>
    /// The entities that nothing blocked still refers to, each before those that it refers to (specs/031). Two that
    /// refer to each other are written in the order of the migrations.
    /// </summary>
    public static IReadOnlyList<EntityShape> Of(SchemaMatch match, Blockage blockage)
    {
        // What a blocked entity would take the table of is left too: a rename is not of a kept entity.
        var waiting = match
            .NewEntities.Concat(match.Pairs.Select(x => x.Target))
            .Where(x => blockage.Holds(x.QualifiedName))
            .ToList();

        var keepable = match
            .GoneEntities.Where(x => !waiting.Any(y => y.CollidesOnTableWith(x)))
            .ToList();

        // A blocked entity is left as it is, and what it refers to has to stay live.
        var holders = match
            .Pairs.Where(x => blockage.Holds(x.QualifiedName))
            .Select(x => x.Source)
            .Concat(match.GoneEntities.Except(keepable))
            .ToList();

        while (keepable.FirstOrDefault(x => holders.Any(y => Refers(y, x))) is { } held)
        {
            keepable.Remove(held);
            holders.Add(held);
        }

        return ReferrersFirst(keepable);
    }

    private static List<EntityShape> ReferrersFirst(List<EntityShape> waiting)
    {
        var ordered = new List<EntityShape>();

        while (waiting.Count > 0)
        {
            var next =
                waiting.FirstOrDefault(x => !waiting.Any(y => y != x && Refers(y, x)))
                ?? waiting[0];

            ordered.Add(next);
            waiting.Remove(next);
        }

        return ordered;
    }

    private static bool Refers(EntityShape from, EntityShape to) =>
        from.Module == to.Module && from.Members.Any(x => x.IsReference && x.Type == to.Name);
}
