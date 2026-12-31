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
        var keepable = match.GoneEntities.Where(x => !IsTakenOver(x, match, blockage)).ToList();

        // A blocked entity is left as it is, and what it refers to has to stay live.
        var holders = match
            .Pairs.Where(x => blockage.Holds(x.QualifiedName))
            .Select(x => x.Source)
            .Concat(match.GoneEntities.Except(keepable))
            .Concat(StayingUnderViews(match, blockage))
            .ToList();

        while (
            keepable.FirstOrDefault(x => holders.Any(y => y != x && y.RefersTo(x.QualifiedName)))
                is { } held
        )
        {
            keepable.Remove(held);
            holders.Add(held);
        }

        return ReferrersFirst(keepable);
    }

    // A person makes way for the view of a table. Until then the table is there, and so is an external entity that it
    // refers to, or whose view waits. While something is blocked, all that have the name of a view are.
    private static IReadOnlyList<EntityShape> StayingUnderViews(
        SchemaMatch match,
        Blockage blockage
    )
    {
        var tables = match.UnderViews.Where(x => !x.Model.IsExternal).ToList();

        return
        [
            .. match
                .UnderViews.Intersect(match.GoneEntities)
                .Where(x =>
                    blockage.Entities.Count > 0
                    || !x.Model.IsExternal
                    || tables.Any(y => y.RefersTo(x.QualifiedName))
                    || match.ViewsBehindATable.Contains(x.QualifiedName)
                ),
        ];
    }

    /// <summary>
    /// Whether a blocked entity would take the table of one that left: it may be the same under another name, and a rename
    /// is not of a kept entity.
    /// </summary>
    public static bool IsTakenOver(EntityShape left, SchemaMatch match, Blockage blockage) =>
        match
            .NewEntities.Concat(match.Pairs.Select(x => x.Target))
            .Any(x => blockage.Holds(x.QualifiedName) && x.SharesATableNameWith(left));

    /// <summary>The entities, each before those that it refers to.</summary>
    public static IReadOnlyList<EntityShape> ReferrersFirst(IEnumerable<EntityShape> entities)
    {
        var waiting = entities.ToList();
        var ordered = new List<EntityShape>();

        while (waiting.Count > 0)
        {
            var next =
                waiting.FirstOrDefault(x =>
                    !waiting.Any(y => y != x && y.RefersTo(x.QualifiedName))
                ) ?? waiting[0];

            ordered.Add(next);
            waiting.Remove(next);
        }

        return ordered;
    }
}
