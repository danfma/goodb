using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Ir;

namespace Goodb.Migrations.Changes;

/// <summary>
/// Pairs the constraints of a table with those it is to have, by what they say, in the SQL that the database at hand
/// writes a condition in.
/// </summary>
internal static class ConstraintPairs
{
    private static readonly Regex QuotedName = new(
        "\"([^\"]*)\"",
        RegexOptions.None,
        TimeSpan.FromSeconds(1)
    );

    private static readonly Dictionary<string, string> NoRenames = [];

    /// <summary>
    /// The pairs, what goes and what comes. The columns of those of
    /// <paramref name="before"/> are read under the names that <paramref name="renamed"/> gives them.
    /// </summary>
    public static ConstraintPairing Of(
        IReadOnlyList<ConstraintDef> before,
        IReadOnlyList<ConstraintDef> after,
        IReadOnlyDictionary<string, string> renamed,
        Func<ConstraintDef, string> condition
    )
    {
        var left = after.ToList();
        var pairs = new List<ConstraintPair>();

        var waiting = before
            .Select(x =>
            {
                var now = x with { Columns = [.. x.Columns.Select(c => Renamed(renamed, c))] };

                return (Was: x, Now: now, Says: Says(now, renamed, condition));
            })
            .ToList();

        // Those that keep their name are paired first: two of them may say the same.
        var unpaired = waiting.Where(x => !Take(x, y => y.Name == x.Now.Name)).ToList();

        var removed = unpaired.Where(x => !Take(x, _ => true)).Select(x => x.Was).ToList();

        return new ConstraintPairing(pairs, removed, left);

        bool Take(
            (ConstraintDef Was, ConstraintDef Now, string Says) constraint,
            Func<ConstraintDef, bool> alsoHolds
        )
        {
            if (!TakeSame(left, constraint.Says, alsoHolds, condition, out var found))
            {
                return false;
            }

            pairs.Add(new ConstraintPair(constraint.Now, found));

            return true;
        }
    }

    /// <summary>The name that a column has after the renames.</summary>
    public static string Renamed(IReadOnlyDictionary<string, string> renamed, string column) =>
        renamed.TryGetValue(column, out var name) ? name : column;

    private static bool TakeSame(
        List<ConstraintDef> left,
        string says,
        Func<ConstraintDef, bool> alsoHolds,
        Func<ConstraintDef, string> condition,
        [NotNullWhen(true)] out ConstraintDef? constraint
    )
    {
        var at = left.FindIndex(x => Says(x, NoRenames, condition) == says && alsoHolds(x));
        constraint = at < 0 ? null : left[at];

        if (at >= 0)
        {
            left.RemoveAt(at);
        }

        return at >= 0;
    }

    // What a constraint holds a row to, in the names the columns have now.
    private static string Says(
        ConstraintDef constraint,
        IReadOnlyDictionary<string, string> renamed,
        Func<ConstraintDef, string> condition
    )
    {
        var written = constraint.Condition is null ? string.Empty : condition(constraint);

        // The SQL of a check is written as it is, whatever its columns are called (061).
        var said = constraint.Condition is SqlCondition ? written : WithNames(written, renamed);

        return $"{constraint.Kind}|{string.Join(",", constraint.Columns)}|{said}";
    }

    /// <summary>A text of SQL with the columns that it names under their new names.</summary>
    // A text of SQL has its quote doubled inside, so every other piece between quotes is outside of one.
    public static string WithNames(string sql, IReadOnlyDictionary<string, string> renamed)
    {
        var pieces = sql.Split('\'');

        for (var i = 0; i < pieces.Length; i += 2)
        {
            pieces[i] = QuotedName.Replace(
                pieces[i],
                x =>
                    renamed.TryGetValue(x.Groups[1].Value, out var name)
                        ? "\"" + name + "\""
                        : x.Value
            );
        }

        return string.Join("'", pieces);
    }
}

/// <summary>A constraint that a table keeps, as it was and as it is to be.</summary>
internal sealed record ConstraintPair(ConstraintDef Before, ConstraintDef After);

/// <summary>What becomes of the constraints of a table.</summary>
/// <param name="Pairs">Those that stay; <c>Before</c> has the columns under their new names.</param>
/// <param name="Removed">Those that go, as they were.</param>
/// <param name="Added">Those that come.</param>
internal sealed record ConstraintPairing(
    IReadOnlyList<ConstraintPair> Pairs,
    IReadOnlyList<ConstraintDef> Removed,
    IReadOnlyList<ConstraintDef> Added
);
