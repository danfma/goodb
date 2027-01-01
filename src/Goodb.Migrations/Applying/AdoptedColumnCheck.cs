using System.Data.Common;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Looks for the columns that a migration adopts as computed by the database (116), before anything of it runs.
/// </summary>
internal static class AdoptedColumnCheck
{
    /// <returns>Why a column of the database is not that of the file (<c>ORM575</c>), or null.</returns>
    public static async ValueTask<MigrationRefusal?> RefusalAsync(
        IRunLock held,
        ITableLookup catalog,
        PreparedMigration migration,
        IReadOnlyList<string> applied,
        CancellationToken cancellationToken
    )
    {
        if (migration.AdoptedColumns.Count == 0)
        {
            return null;
        }

        var others = new List<string>();

        try
        {
            // An expression is not compared under what the migration before left set.
            await held.ResetAsync(cancellationToken).ConfigureAwait(false);

            foreach (var (adopted, source) in migration.AdoptedColumns)
            {
                var found = await catalog
                    .ComputedColumnAsync(adopted.Table, adopted.Column, cancellationToken)
                    .ConfigureAwait(false);

                // What is read from a column is not left in doubt.
                var problem =
                    found.Differences.Count > 0 ? found.SaidOfDifferences
                    : found.Unread is { } reason ? found.SaidOfExpression(reason)
                    : null;

                if (problem is not null)
                {
                    others.Add($"{source}: {problem}");
                }
            }
        }
        catch (DbException failure)
        {
            return MigrationRefusal.NotApplied(
                migration,
                $"The columns that it adopts could not be looked for: {failure.Message}",
                applied
            );
        }

        return others.Count > 0
            ? MigrationRefusal.UnadoptedColumns(migration, others, applied)
            : null;
    }
}
