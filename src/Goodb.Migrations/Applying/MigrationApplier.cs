using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Applying;

/// <summary>What an apply did.</summary>
/// <param name="Applied">The migrations it applied, in order.</param>
/// <param name="Refusal">Why it stopped before the last one, or null.</param>
internal sealed record ApplyReport(IReadOnlyList<string> Applied, MigrationRefusal? Refusal)
{
    /// <summary>What was said before they ran.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Applies to a database the migrations that its history does not have, in order, each in a transaction
/// with its record (031, piece G). All of them run on the session that holds the lock of the database, which is made
/// clean before each.
/// </summary>
internal sealed class MigrationApplier(
    IMigrationDatabase database,
    IDataSource dataSource,
    string toolVersion,
    HistorySchema? historySchema = null
)
{
    private readonly HistorySchema _historySchema = historySchema ?? HistorySchema.Default;

    /// <param name="source">The migrations of the directory.</param>
    /// <param name="allowDestructive">Whether a migration that drops something may run.</param>
    /// <param name="onApplied">Told each migration once it is committed, so that it is known when a later one throws.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="MigrationCanceledException">Cancelled in a migration without a transaction.</exception>
    public async ValueTask<ApplyReport> ApplyAsync(
        IMigrationSource source,
        bool allowDestructive = false,
        Action<string>? onApplied = null,
        CancellationToken cancellationToken = default
    )
    {
        var sequence = source.Sequence;
        var applied = new List<string>();
        var clash = MigrationRefusal.InTheSchemaOfTheHistory(sequence.Migrations, _historySchema);

        if (clash is not null)
        {
            return new ApplyReport(applied, clash);
        }

        await using var held = await database
            .LockAsync(dataSource, cancellationToken)
            .ConfigureAwait(false);

        var history = database.HistoryOf(held.Session, _historySchema);

        var reading = await history
            .ReadAsync(held.Session, cancellationToken)
            .ConfigureAwait(false);

        var refusal = reading.Refusal ?? Disagreements(sequence, reading.Records).FirstOrDefault();

        if (refusal is not null)
        {
            return new ApplyReport(applied, refusal);
        }

        var plan = source.PendingAfter(reading.Records);

        if (plan.Refusal is not null)
        {
            return new ApplyReport(applied, plan.Refusal);
        }

        var pending = plan.Migrations;
        IReadOnlyList<string> warnings = [.. plan.Warnings, .. pending.SelectMany(x => x.Notes)];

        foreach (var migration in pending)
        {
            var barred =
                migration.Unwritable
                ?? (
                    migration.Drops.Count > 0 && !allowDestructive
                        ? MigrationRefusal.Destructive(migration)
                        : null
                );

            if (barred is not null)
            {
                return new ApplyReport(applied, barred) { Warnings = warnings };
            }

            var run = new MigrationRun(
                held,
                history,
                database.Statements,
                migration,
                applied,
                toolVersion
            );
            var outcome = await run.RunAsync(cancellationToken).ConfigureAwait(false);

            if (outcome.Refusal is not null)
            {
                return new ApplyReport(applied, outcome.Refusal) { Warnings = warnings };
            }

            if (outcome.Lost is { } unanswered)
            {
                // The connection is given back first: the pool may have no other.
                await held.DisposeAsync().ConfigureAwait(false);

                var isRecorded = await IsRecordedAsync(history, migration).ConfigureAwait(false);

                if (isRecorded != true)
                {
                    var notKnown = MigrationRefusal.NotKnown(
                        migration,
                        unanswered,
                        wasRead: isRecorded is not null,
                        applied
                    );

                    return new ApplyReport(applied, notKnown) { Warnings = warnings };
                }
            }

            applied.Add(migration.File.Label);
            onApplied?.Invoke(migration.File.Label);

            // Without the session of the lock the run ends here.
            if (outcome.Lost is { } lost && migration != pending[^1])
            {
                var rest = MigrationRefusal.AppliedUnanswered(migration, lost.Failure);

                return new ApplyReport(applied, rest) { Warnings = warnings };
            }
        }

        return new ApplyReport(applied, null) { Warnings = warnings };
    }

    // With a new connection, and not with the token of the call: the run is over, and this says how it ended.
    // Null when the history cannot be read, which says nothing of the record.
    private async ValueTask<bool?> IsRecordedAsync(
        IHistoryRecords history,
        PreparedMigration migration
    )
    {
        try
        {
            await using var session = await dataSource
                .OpenAsync(CancellationToken.None)
                .ConfigureAwait(false);

            var reading = await history
                .ReadAsync(session, CancellationToken.None)
                .ConfigureAwait(false);

            return reading.Records.Any(x =>
                x.Name == migration.File.Name && x.Hash == migration.Hash
            );
        }
        catch (DbException)
        {
            return null;
        }
    }

    /// <summary>
    /// What the history and the files disagree on (<c>ORM240</c>, <c>ORM241</c>): an applied migration has to have its
    /// file, with the content it was applied with.
    /// </summary>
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
