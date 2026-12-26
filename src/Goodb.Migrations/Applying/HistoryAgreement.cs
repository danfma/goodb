using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The rule that a history holds the files to: an applied migration has to have its file, with the content it was applied
/// with.
/// </summary>
internal static class HistoryAgreement
{
    /// <summary>What the history and the files disagree on (<c>ORM240</c>, <c>ORM241</c>).</summary>
    public static IEnumerable<MigrationRefusal> Disagreements(
        MigrationSequence sequence,
        IReadOnlyList<HistoryRecord> records
    )
    {
        var byName = sequence.Migrations.ToDictionary(x => x.File.Name);

        foreach (var record in records)
        {
            if (!byName.TryGetValue(record.Name, out var migration))
            {
                yield return MigrationRefusal.Of(
                    DiagnosticDescriptors.AppliedMigrationWithoutFile,
                    record.Name,
                    WhereItWent(sequence, records, record)
                );
            }
            else if (migration.Hash != record.Hash)
            {
                yield return MigrationRefusal.Of(
                    DiagnosticDescriptors.AppliedMigrationChanged,
                    record.Name
                );
            }
        }
    }

    private static string WhereItWent(
        MigrationSequence sequence,
        IReadOnlyList<HistoryRecord> records,
        HistoryRecord missing
    )
    {
        var renamed = sequence.Migrations.FirstOrDefault(x =>
            x.Hash == missing.Hash && records.All(y => y.Name != x.File.Name)
        );

        return renamed is null
            ? "it is ahead of this directory"
            : $"'{renamed.File.Label}' has its content under another name; run 'goodb migration mark {missing.Name} "
                + $"--forget' and 'goodb migration mark {renamed.File.Name.Value} --applied'; "
                + "a migration recorded later that needs it is forgotten before, and marked again after";
    }
}
