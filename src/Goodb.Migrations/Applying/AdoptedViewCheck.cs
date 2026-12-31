using System.Data.Common;

namespace Goodb.Migrations.Applying;

/// <summary>Compares the views that a migration adopts with those of the database, before anything of it runs (099).</summary>
internal static class AdoptedViewCheck
{
    /// <returns>Why a view of the database is not that of the file (<c>ORM691</c>), or null.</returns>
    public static async ValueTask<MigrationRefusal?> RefusalAsync(
        IRunLock held,
        IViewLookup catalog,
        PreparedMigration migration,
        IReadOnlyList<string> applied,
        CancellationToken cancellationToken
    )
    {
        if (migration.AdoptedViews.Count == 0)
        {
            return null;
        }

        var others = new List<string>();
        var overRowSecurity = new List<string>();

        try
        {
            // A query is not compared under what the migration before left set.
            await held.ResetAsync(cancellationToken).ConfigureAwait(false);

            foreach (var (adopted, _) in migration.AdoptedViews)
            {
                var difference = await catalog
                    .UnadoptedAsync(adopted.View, cancellationToken)
                    .ConfigureAwait(false);

                if (difference is not null)
                {
                    others.Add(difference);

                    continue;
                }

                overRowSecurity.AddRange(
                    await catalog
                        .RowSecurityUnderAsync(adopted.View, cancellationToken)
                        .ConfigureAwait(false)
                );
            }
        }
        catch (DbException failure)
        {
            return MigrationRefusal.NotApplied(
                migration,
                $"The views that it adopts could not be looked for: {failure.Message}",
                applied
            );
        }

        return others.Count > 0 ? MigrationRefusal.Unadopted(migration, others, applied)
            : overRowSecurity.Count > 0
                ? MigrationRefusal.OverRowSecurity(migration, overRowSecurity, applied)
            : null;
    }
}
