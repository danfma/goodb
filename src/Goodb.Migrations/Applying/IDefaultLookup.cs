using Goodb.Migrations.Translation;

namespace Goodb.Migrations.Applying;

/// <summary>Looks in a database for the <c>DEFAULT</c> of each column that an <c>insert</c> leaves to its table (125).</summary>
internal interface IDefaultLookup
{
    /// <param name="tables">The tables that are there, with the columns that are.</param>
    /// <param name="kept">The columns that are kept, of which nothing is asked.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask<DefaultReview> ReviewAsync(
        IReadOnlyList<PhysicalTable> tables,
        IReadOnlySet<(string Entity, string Column)> kept,
        CancellationToken cancellationToken
    );
}
