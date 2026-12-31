using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The indexes (063) of an entity that is adopted (049) and that its <c>external</c> declaration did not say: <c>adopt</c>
/// would only say that the table has them, and nothing would ever make them.
/// </summary>
internal static class AdoptedIndexes
{
    private static readonly string[] Reason =
    [
        "'adopt' of an entity makes nothing in its table, so an index that the external declaration did not have is",
        "made here. If the table has it already, write 'adopt' in the place of 'add': apply refuses an index whose",
        "name is taken, and makes another beside one of another name.",
    ];

    /// <summary>Those that the declaration before said, which the <c>adopt</c> says again.</summary>
    public static IReadOnlyList<IndexModel> StatedBy(EntityPair pair) => Of(pair, isStated: true);

    /// <summary>Those that it did not say, which are added after the <c>adopt</c>.</summary>
    public static IReadOnlyList<IndexModel> AddedBy(EntityPair pair) => Of(pair, isStated: false);

    public static IReadOnlyList<ChangeLine> LinesOf(IReadOnlyList<IndexModel> indexes) =>
        [.. indexes.Select((x, i) => Adding(x, i == 0 ? Reason : []))];

    private static ChangeLine Adding(IndexModel index, IReadOnlyList<string> reason)
    {
        // The table holds rows that nothing has held to a unique index, or to a rule of periods.
        var comments =
            index.IsUnique || index.IsNoOverlap
                ? reason.Append(EntityChanges.MayFail).ToArray()
                : reason.ToArray();

        return new ChangeLine($"add {DeclarationText.OfIndex(index)}", comments);
    }

    private static IReadOnlyList<IndexModel> Of(EntityPair pair, bool isStated)
    {
        var stated = Stated(pair);

        return
        [
            .. pair
                .Target.Indexes.Where(x => stated.Contains(x) == isStated)
                .Select(x => x.Declaration),
        ];
    }

    // Each index that the declaration before had is one of these: that of its name, or else one that says the same and
    // may have another name.
    private static HashSet<ComparedIndex> Stated(EntityPair pair)
    {
        var stated = pair
            .Target.Indexes.Where(x => pair.Source.Indexes.Any(x.IsSameAs))
            .ToHashSet();

        var renamed = pair.Source.Indexes.Where(x => !pair.Target.Indexes.Any(x.IsSameAs));

        foreach (var index in renamed)
        {
            var same = pair.Target.Indexes.FirstOrDefault(x =>
                x.SaysTheSameAs(index) && !stated.Contains(x)
            );

            if (same is not null)
            {
                stated.Add(same);
            }
        }

        return stated;
    }
}
