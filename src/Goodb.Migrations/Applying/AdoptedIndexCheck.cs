using System.Data.Common;

namespace Goodb.Migrations.Applying;

/// <summary>Looks for the indexes that a migration adopts, before anything of it runs (063).</summary>
internal static class AdoptedIndexCheck
{
    /// <returns>Why the database does not have what the migration adopts (<c>ORM575</c>), or null.</returns>
    public static async ValueTask<MigrationRefusal?> RefusalAsync(
        IIndexLookup catalog,
        PreparedMigration migration,
        IReadOnlyList<string> applied,
        CancellationToken cancellationToken
    )
    {
        var differences = new List<string>();

        try
        {
            foreach (var (adopted, source) in migration.Adopted)
            {
                var found = await catalog
                    .LookForAsync(adopted.Table, adopted.Index, cancellationToken)
                    .ConfigureAwait(false);

                if (found.Differences.Count > 0)
                {
                    differences.Add(
                        $"{source}: {found.Table} does not have the index {found.Index}: "
                            + string.Join("; ", found.Differences)
                            + "."
                    );
                }
            }
        }
        catch (DbException failure)
        {
            return MigrationRefusal.NotApplied(
                migration,
                $"The database could not be asked for the indexes that it adopts: {failure.Message}",
                applied
            );
        }

        return differences.Count == 0
            ? null
            : MigrationRefusal.Unadopted(migration, differences, applied);
    }
}
