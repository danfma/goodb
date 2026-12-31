using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares the indexes of the schema with those that a database has, and says what differs and what makes it right:
/// the same words for <c>baseline</c>, <c>apply</c> and <c>status</c> (063).
/// </summary>
/// <param name="Differing">The indexes that are missing or are others (<c>ORM574</c>).</param>
/// <param name="DifferingRules">The rules of periods that are (108), which are constraints (<c>ORM645</c>).</param>
/// <param name="Warnings">What differs or was not compared, and is no divergence.</param>
internal sealed record IndexReview(
    IReadOnlyList<string> Differing,
    IReadOnlyList<string> DifferingRules,
    IReadOnlyList<string> Warnings
)
{
    public static IndexReview Empty { get; } = new([], [], []);

    public IReadOnlyList<string> Notes => [.. Differing, .. DifferingRules, .. Warnings];

    /// <param name="catalog">The indexes of the database.</param>
    /// <param name="source">The migrations of the directory.</param>
    /// <param name="tables">The tables to look at, of what the database has of them.</param>
    /// <param name="views">The views to look at, of which a materialized one has indexes (099).</param>
    /// <param name="applied">Those that the database has, in the order it got them.</param>
    /// <param name="compareConditions">Whether to compare predicates of matching partial indexes.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask<IndexReview> OfAsync(
        IIndexLookup catalog,
        IMigrationSource source,
        IReadOnlyList<PhysicalTable> tables,
        IReadOnlyList<ResolvedView> views,
        IReadOnlyList<MigrationName> applied,
        bool compareConditions,
        CancellationToken cancellationToken
    )
    {
        var translation = source.Sequence.Database.Translation;
        var differing = new List<string>();
        var differingRules = new List<string>();
        var warnings = new List<string>();

        var declared = tables
            .SelectMany(x => translation.IndexesKept(x), (table, index) => (table.Table, index))
            .Concat(
                views.SelectMany(
                    x => translation.IndexesKept(x),
                    (view, index) => (view.Name, index)
                )
            );

        foreach (var (table, index) in declared)
        {
            var isRule = index.Period is not null;

            var found = await catalog
                .LookForAsync(table, index, cancellationToken, compareConditions || isRule)
                .ConfigureAwait(false);

            if (isRule)
            {
                found = found.WithConditionAsDifference();
            }

            if (found.Differences.Count > 0)
            {
                var divergences = isRule ? differingRules : differing;
                divergences.Add(Said(found, translation.Written(table, index)!));
            }
            else
            {
                if (found.UnreadKey is { } reason)
                {
                    warnings.Add(found.SaidOfKey(reason));
                }

                if (found.Condition is { } condition)
                {
                    warnings.Add(found.SaidOf(condition));
                }
            }
        }

        return new IndexReview(differing, differingRules, warnings);
    }

    private static string Said(IndexFindings found, string statement) =>
        $"{found.Table} does not have the {found.Kind} {found.Index} as the migrations have it: "
        + $"{string.Join("; ", found.Differences)}. "
        + (found.IsNameTaken ? "Take away what holds the name, and run: " : "Run: ")
        + $"{statement.TrimEnd(';')};";
}
