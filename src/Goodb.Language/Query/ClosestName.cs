using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Query;

/// <summary>Finds the name that a misspelled one most likely stands for.</summary>
internal static class ClosestName
{
    private const int MostEdits = 2;

    /// <summary>
    /// The first of the candidates that takes the fewest edits, at most two and fewer than the letters of
    /// <paramref name="written"/>, or null.
    /// </summary>
    public static string? To(
        string written,
        IEnumerable<(string Name, string Spelled)> candidates
    ) =>
        candidates
            .Select(x => (x.Spelled, Edits: Distance(written, x.Name)))
            .Where(x => x.Edits <= MostEdits && x.Edits < written.Length)
            .OrderBy(x => x.Edits)
            .Select(x => x.Spelled)
            .FirstOrDefault();

    // Levenshtein, one row at a time.
    private static int Distance(string written, string name)
    {
        var row = Enumerable.Range(0, name.Length + 1).ToArray();

        for (var i = 1; i <= written.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;

            for (var j = 1; j <= name.Length; j++)
            {
                var above = row[j];
                var substitution = diagonal + (written[i - 1] == name[j - 1] ? 0 : 1);
                row[j] = System.Math.Min(substitution, System.Math.Min(above, row[j - 1]) + 1);
                diagonal = above;
            }
        }

        return row[name.Length];
    }
}
