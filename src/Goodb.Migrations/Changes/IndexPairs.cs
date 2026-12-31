using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Changes;

/// <summary>Pairs the indexes of a table with those it is to have, by what they say.</summary>
internal static class IndexPairs
{
    private static readonly Dictionary<string, string> NoRenames = [];

    /// <summary>
    /// The pairs, what goes and what comes. The columns of those of <paramref name="before"/> are read under the names
    /// that <paramref name="renamed"/> gives them, and their calls and conditions in the SQL of
    /// <paramref name="renderer"/>.
    /// </summary>
    public static IndexPairing Of(
        IReadOnlyList<IndexDef> before,
        IReadOnlyList<IndexDef> after,
        IReadOnlyDictionary<string, string> renamed,
        SqlDialectRendererBase renderer
    )
    {
        var left = after.ToList();
        var pairs = new List<IndexPair>();
        var waiting = before.Select(x => (Index: x, Says: Says(x, renamed, renderer))).ToList();

        var unpaired = new List<(IndexDef Index, string Says)>();
        var removed = new List<IndexDef>();

        // Those that keep their name are paired first: two of them may say the same.
        foreach (var index in waiting)
        {
            if (!Take(index, x => x.Name == index.Index.Name))
            {
                unpaired.Add(index);
            }
        }

        foreach (var index in unpaired)
        {
            if (!Take(index, _ => true))
            {
                removed.Add(index.Index);
            }
        }

        return new IndexPairing(pairs, removed, left);

        bool Take((IndexDef Index, string Says) index, Func<IndexDef, bool> alsoHolds)
        {
            var at = left.FindIndex(x =>
                alsoHolds(x) && Says(x, NoRenames, renderer) == index.Says
            );

            if (at < 0)
            {
                return false;
            }

            pairs.Add(new IndexPair(index.Index, left[at]));
            left.RemoveAt(at);

            return true;
        }
    }

    private static string Says(
        IndexDef index,
        IReadOnlyDictionary<string, string> renamed,
        SqlDialectRendererBase renderer
    )
    {
        // The SQL of a condition is written as it is, whatever its columns are called (061).
        var written = index.Condition switch
        {
            null => string.Empty,
            SqlCondition sql => renderer.IndexCondition(sql),
            { } condition => QuotedNames.Renamed(renderer.IndexCondition(condition), renamed),
        };

        string NameOf(string column) => ConstraintPairs.Renamed(renamed, column);

        var said = IndexDefinitions.Said(
            index,
            NameOf,
            x => renderer.IndexKey(x.WithColumns(NameOf)),
            written
        );

        // A member that turns optional takes another place in the key of SQLite (101).
        var parts = index
            .Columns.SelectMany(x => renderer.IndexKeyParts(x.WithColumns(NameOf)))
            .Select(x => x.Sql);

        return $"{said}|{string.Join(",", parts)}";
    }
}

/// <summary>An index that a table keeps, as it was and as it is to be.</summary>
internal sealed record IndexPair(IndexDef Before, IndexDef After);

/// <summary>What becomes of the indexes of a table.</summary>
/// <param name="Pairs">Those that stay, under the name they had and the one they are to have.</param>
/// <param name="Removed">Those that go.</param>
/// <param name="Added">Those that come.</param>
internal sealed record IndexPairing(
    IReadOnlyList<IndexPair> Pairs,
    IReadOnlyList<IndexDef> Removed,
    IReadOnlyList<IndexDef> Added
);
