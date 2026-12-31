using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Views;

namespace Goodb.Migrations.Applying;

/// <summary>What a database has of a view (099).</summary>
/// <param name="Name">The view, as the database names it.</param>
/// <param name="IsThere">Whether something of that name is there.</param>
internal sealed record ViewFindings(string Name, bool IsThere)
{
    /// <summary>What keeps it from being the view that the migrations made, each with how to correct it.</summary>
    public IReadOnlyList<string> Differences { get; init; } = [];

    /// <summary>What there is to say of its query, or null.</summary>
    public string? Warning { get; init; }
}

/// <summary>Looks in a database for the views that the migrations made, adopt or only read (099).</summary>
internal interface IViewLookup
{
    /// <param name="view">A view of the replayed state.</param>
    /// <param name="comparesQueries">Whether to compare its query, where that takes a transaction.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<ViewFindings> LookForAsync(
        ResolvedView view,
        bool comparesQueries,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Why the view of the database is not one that a migration adopts, or null. One whose query could not be compared is
    /// not taken for it.
    /// </summary>
    /// <param name="view">The view, as the migration says it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<string?> UnadoptedAsync(ResolvedView view, CancellationToken cancellationToken);

    /// <summary>
    /// The tables with row level security under those of these views that the database keeps the rows of, each with what it is
    /// read through: such a view shows everyone what its owner read (<c>ORM699</c>). There are none under another view. One
    /// statement asks for all that are materialized in the migrations, and another for those that only the database keeps.
    /// </summary>
    /// <param name="views">Views of the replayed state.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<IReadOnlyList<string>> RowSecurityUnderAsync(
        IReadOnlyList<ResolvedView> views,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// For each table with row level security that the view reads, directly or through others, where the
    /// policies stop to hold who asks: the view that reads it, with the rights of its owner, or one on the way that keeps rows.
    /// </summary>
    /// <param name="view">What the database calls the view.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<IReadOnlyList<string>> UnheldReadsAsync(
        TableRef view,
        CancellationToken cancellationToken
    );

    /// <summary>The first words of the statement that makes the view there.</summary>
    string CreationOf(ResolvedView view);
}
