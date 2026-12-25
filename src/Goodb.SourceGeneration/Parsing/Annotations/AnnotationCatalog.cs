using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>An annotation that exists.</summary>
/// <param name="Name">Its name after <c>@</c>.</param>
/// <param name="Constraint">The constraint it declares, or <see langword="null"/> when it declares none.</param>
/// <param name="Fewest">The fewest positional arguments it takes over a member.</param>
/// <param name="Most">The most it takes there.</param>
internal sealed record AnnotationDefinition(
    string Name,
    ConstraintKind? Constraint,
    int Fewest,
    int Most
);

/// <summary>The annotations of GoodbQL.</summary>
internal static class AnnotationCatalog
{
    public const string Column = "column";
    public const string Table = "table";
    public const string Schema = "schema";

    private static readonly AnnotationDefinition[] All =
    [
        new("primary", ConstraintKind.Primary, 0, 0),
        new("concurrency", ConstraintKind.Concurrency, 0, 0),
        new("unique", ConstraintKind.Unique, 0, 0),
        new("check", ConstraintKind.Check, 0, 0),
        new("one_of", ConstraintKind.OneOf, 1, int.MaxValue),
        new("max", ConstraintKind.Max, 1, 1),
        new("min", ConstraintKind.Min, 1, 1),
        new("max_exclusive", ConstraintKind.MaxExclusive, 1, 1),
        new("min_exclusive", ConstraintKind.MinExclusive, 1, 1),
        new("max_length", ConstraintKind.MaxLength, 1, 1),
        new("min_length", ConstraintKind.MinLength, 1, 1),
        new("length", ConstraintKind.Length, 1, 1),
        new("range", ConstraintKind.Range, 2, 2),
        new("regex", ConstraintKind.Regex, 1, 1),
        new(Column, null, 1, 1),
        new(Table, null, 0, 1),
        new(Schema, null, 1, 1),
    ];

    public static AnnotationDefinition? Find(string name) =>
        All.FirstOrDefault(x => x.Name == name);

    /// <summary>The name that takes the fewest edits to reach from <paramref name="name"/>.</summary>
    public static string ClosestTo(string name) =>
        All.OrderBy(x => Edits(name, x.Name)).First().Name;

    // Levenshtein distance, one row at a time.
    private static int Edits(string from, string to)
    {
        var row = Enumerable.Range(0, to.Length + 1).ToArray();

        for (var i = 1; i <= from.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;

            for (var j = 1; j <= to.Length; j++)
            {
                var above = row[j];
                var substitution = diagonal + (from[i - 1] == to[j - 1] ? 0 : 1);
                row[j] = System.Math.Min(substitution, System.Math.Min(above, row[j - 1]) + 1);
                diagonal = above;
            }
        }

        return row[to.Length];
    }
}
