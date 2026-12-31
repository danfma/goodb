using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Applying;

/// <summary>The views of the applied migrations, held to those of a database (099, <c>ORM691</c>).</summary>
/// <param name="Differing">Those that are missing, or are not what the migrations made.</param>
/// <param name="Warnings">Those of another query, or whose query was not compared.</param>
internal sealed record ViewReview(IReadOnlyList<string> Differing, IReadOnlyList<string> Warnings)
{
    public static ViewReview Empty { get; } = new([], []);

    /// <summary>The materialized ones that keep what row level security holds back (<c>ORM699</c>).</summary>
    public IReadOnlyList<string> OverRowSecurity { get; init; } = [];

    /// <summary>Those that are there as they were made, whose indexes can be looked for.</summary>
    public IReadOnlyList<ResolvedView> There { get; init; } = [];

    public IEnumerable<string> Notes => [.. Differing, .. OverRowSecurity, .. Warnings];

    /// <param name="catalog">The views of the database.</param>
    /// <param name="source">The migrations of the directory.</param>
    /// <param name="applied">Those that the database has, in the order it got them.</param>
    /// <param name="comparesQueries">Whether to compare their queries, where that takes a transaction.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask<ViewReview> OfAsync(
        IViewLookup catalog,
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        bool comparesQueries,
        CancellationToken cancellationToken
    )
    {
        var differing = new List<string>();
        var warnings = new List<string>();
        var there = new List<ResolvedView>();
        var keeping = new List<ResolvedView>();

        foreach (var view in source.ViewsAfter(applied))
        {
            var found = await catalog
                .LookForAsync(view, comparesQueries, cancellationToken)
                .ConfigureAwait(false);

            if (!found.IsThere)
            {
                differing.Add(
                    $"The view {found.Name} is not there, which {MakerOf(source, applied, view)} made. "
                        + $"Run its '{catalog.CreationOf(view)}', which 'goodb migration script' writes."
                );
            }

            differing.AddRange(found.Differences);

            if (found.Warning is { } warning)
            {
                warnings.Add(warning);
            }

            // It shows what it keeps, whatever else of it is another. A plain view that differs may be one that keeps rows.
            if (found.IsThere && (view.IsMaterialized || found.Differences.Count > 0))
            {
                keeping.Add(view);
            }

            if (found.IsThere && found.Differences.Count == 0)
            {
                there.Add(view);
            }
        }

        var overRowSecurity = await catalog
            .RowSecurityUnderAsync(keeping, cancellationToken)
            .ConfigureAwait(false);

        return new ViewReview(differing, warnings)
        {
            OverRowSecurity = overRowSecurity,
            There = there,
        };
    }

    // The first of them after which there is a view of that name.
    private static string MakerOf(
        IMigrationSource source,
        IReadOnlyList<MigrationName> applied,
        ResolvedView view
    )
    {
        var count = Enumerable
            .Range(1, applied.Count)
            .First(x => source.ViewsAfter([.. applied.Take(x)]).Any(y => y.Name.Equals(view.Name)));

        var name = applied[count - 1];

        return source.Sequence.Migrations.First(x => x.File.Name == name).File.Label;
    }
}
