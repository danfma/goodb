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

/// <summary>Looks in a database for the views that the migrations made (099).</summary>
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
}
