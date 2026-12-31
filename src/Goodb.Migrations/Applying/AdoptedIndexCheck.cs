using System.Data.Common;

namespace Goodb.Migrations.Applying;

/// <summary>What was found of the indexes that a migration adopts.</summary>
/// <param name="Refusal">Why the database does not have what the migration adopts (<c>ORM575</c>), or null.</param>
/// <param name="Warnings">The conditions that could not be compared, each with the reason.</param>
internal sealed record AdoptedIndexFindings(
    MigrationRefusal? Refusal,
    IReadOnlyList<string> Warnings
);

/// <summary>An index that a migration adopts and the database does not have.</summary>
/// <param name="Kind">What it is: an index, or the constraint of a rule of periods (108).</param>
/// <param name="Said">What differs, with the statement that adopts it.</param>
/// <param name="IsOfCondition">Whether all but its condition is as the migration says it.</param>
/// <param name="Cited">The conditions that <paramref name="Said"/> cites.</param>
internal readonly record struct UnadoptedIndex(
    SoughtKind Kind,
    string Said,
    bool IsOfCondition,
    IReadOnlyList<string> Cited
);

/// <summary>Looks for the indexes that a migration adopts, before anything of it runs (063).</summary>
internal static class AdoptedIndexCheck
{
    public static async ValueTask<AdoptedIndexFindings> LookForAsync(
        IRunLock held,
        IIndexLookup catalog,
        PreparedMigration migration,
        IReadOnlyList<string> applied,
        CancellationToken cancellationToken
    )
    {
        var unadopted = new List<UnadoptedIndex>();
        var warnings = new List<string>();

        try
        {
            // The condition of an adopted index is not compared under what the migration before left set.
            if (migration.Adopted.Count > 0)
            {
                await held.ResetAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var (adopted, source) in migration.Adopted)
            {
                var found = await catalog
                    .LookForAsync(
                        adopted.Table,
                        adopted.Index,
                        cancellationToken,
                        compareCondition: true
                    )
                    .ConfigureAwait(false);

                if (Unadopted(found, source.ToString()) is { } difference)
                {
                    unadopted.Add(difference);
                }
                else if (found.Condition is IndexConditionComparison.NotCompared notCompared)
                {
                    warnings.Add($"{source}: {found.SaidOf(notCompared)}");
                }
            }
        }
        catch (DbException failure)
        {
            var unasked = MigrationRefusal.NotApplied(
                migration,
                $"The indexes that it adopts could not be looked for: {failure.Message}",
                applied
            );

            return new AdoptedIndexFindings(unasked, warnings);
        }

        var refusal =
            unadopted.Count == 0 ? null : MigrationRefusal.Unadopted(migration, unadopted, applied);

        return new AdoptedIndexFindings(refusal, warnings);
    }

    private static UnadoptedIndex? Unadopted(IndexFindings found, string source)
    {
        var lacked = $"{source}: {found.Table} does not have the {found.Kind} {found.Index}";

        if (found.Differences.Count > 0)
        {
            return new UnadoptedIndex(
                found.Kind,
                $"{lacked}: {string.Join("; ", found.Differences)}.",
                IsOfCondition: false,
                Cited: []
            );
        }

        // What an index is over is not left in doubt, as whether two rows are one depends on it (101).
        if (found.UnreadKey is { } reason)
        {
            return new UnadoptedIndex(
                found.Kind,
                $"{source}: {found.SaidOfKey(reason)}",
                IsOfCondition: false,
                Cited: []
            );
        }

        return found.Condition is IndexConditionComparison.Differs(var actual, var declared)
            ? new UnadoptedIndex(
                found.Kind,
                $"{lacked}: its condition is {actual}, and the declared one is {declared}.",
                IsOfCondition: true,
                Cited: [actual, declared]
            )
            : null;
    }
}
