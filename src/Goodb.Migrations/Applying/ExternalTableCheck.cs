using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares the external entities with the tables that a database has for them (049), and the external views with its
/// views (099).
/// </summary>
internal static class ExternalTableCheck
{
    /// <returns>Why the database does not have what the external entities declare (<c>ORM436</c>), or null.</returns>
    public static async ValueTask<MigrationRefusal?> RefusalAsync(
        ITableLookup catalog,
        IReadOnlyList<PhysicalTable> externals,
        CancellationToken cancellationToken
    )
    {
        var differences = new List<string>();

        foreach (var table in externals)
        {
            differences.AddRange(
                await catalog
                    .DifferencesOfExternalAsync(table, cancellationToken)
                    .ConfigureAwait(false)
            );
        }

        return differences.Count == 0
            ? null
            : MigrationRefusal.Of(
                DiagnosticDescriptors.ExternalTableDiffers,
                $"The database does not have what the external {(externals.Any(x => x.External!.IsView) ? "entities and views" : "entities")} declare:\n  "
                    + string.Join("\n  ", differences)
            );
    }
}
