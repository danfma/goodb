using System.Data.Common;

namespace Goodb.Migrations.Applying;

/// <summary>What was found of the indexes that a migration adopts.</summary>
/// <param name="Refusal">Why the database does not have what the migration adopts (<c>ORM575</c>), or null.</param>
/// <param name="Warnings">The conditions that could not be compared, each with the reason.</param>
internal sealed record AdoptedIndexFindings(
    MigrationRefusal? Refusal,
    IReadOnlyList<string> Warnings
);

/// <summary>Looks for the indexes that a migration adopts, before anything of it runs (063).</summary>
internal static class AdoptedIndexCheck
{
    public static async ValueTask<AdoptedIndexFindings> LookForAsync(
        IIndexLookup catalog,
        PreparedMigration migration,
        IReadOnlyList<string> applied,
        CancellationToken cancellationToken
    )
    {
        var differences = new List<(string Said, bool IsOfCondition)>();
        var warnings = new List<string>();

        try
        {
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

                Sort(found, source.ToString(), differences, warnings);
            }
        }
        catch (DbException failure)
        {
            var unasked = MigrationRefusal.NotApplied(
                migration,
                $"The database could not be asked for the indexes that it adopts: {failure.Message}",
                applied
            );

            return new AdoptedIndexFindings(unasked, warnings);
        }

        var refusal =
            differences.Count == 0
                ? null
                : MigrationRefusal.Unadopted(
                    migration,
                    [.. differences.Select(x => x.Said)],
                    differences.Any(x => x.IsOfCondition),
                    applied
                );

        return new AdoptedIndexFindings(refusal, warnings);
    }

    private static void Sort(
        IndexFindings found,
        string source,
        List<(string Said, bool IsOfCondition)> differences,
        List<string> warnings
    )
    {
        var lacked = $"{source}: {found.Table} does not have the index {found.Index}";

        if (found.Differences.Count > 0)
        {
            differences.Add(($"{lacked}: {string.Join("; ", found.Differences)}.", false));
        }
        else if (found.Condition is IndexConditionComparison.Differs(var actual, var declared))
        {
            var said = $"{lacked}: its condition is {actual}, and the declared one is {declared}.";

            differences.Add((said, true));
        }
        else if (found.Condition is IndexConditionComparison.NotCompared notCompared)
        {
            warnings.Add($"{source}: {found.SaidOf(notCompared)}");
        }
    }
}
