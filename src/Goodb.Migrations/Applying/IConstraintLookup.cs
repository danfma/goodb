using Goodb.Migrations.Translation;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Looks in a database catalog for the constraints and foreign keys of the live tables of a replayed schema.
/// </summary>
internal interface IConstraintLookup
{
    /// <summary>
    /// Reads the constraints and foreign keys of <paramref name="tables"/> from the database catalog and compares them
    /// against what the applied migrations declare. A table that is not in the database has nothing to compare.
    /// </summary>
    ValueTask<ConstraintCatalogReview> ReviewAsync(
        IReadOnlyList<PhysicalTable> tables,
        CancellationToken cancellationToken
    );
}
