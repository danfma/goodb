using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>The entities whose table is renamed or moved, each after the one that leaves the table it takes.</summary>
internal static class TableRenameOrder
{
    /// <summary>Two that exchange their tables are written in the order they come in.</summary>
    public static IReadOnlyList<EntityPair> Of(IEnumerable<EntityPair> pairs)
    {
        var waiting = pairs.Where(x => !x.Source.HasTableOf(x.Target)).ToList();
        var ordered = new List<EntityPair>();

        while (waiting.Count > 0)
        {
            var next =
                waiting.FirstOrDefault(x =>
                    !waiting.Any(y => y != x && x.Target.CollidesOnTableWith(y.Source))
                ) ?? waiting[0];

            ordered.Add(next);
            waiting.Remove(next);
        }

        return ordered;
    }
}
