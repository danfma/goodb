using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Recording;

/// <summary>
/// Writes to the history of a database the hashes of the files that were converted and change nothing of what ran:
/// <c>mark --converted</c> (031). It holds the lock of the database, and writes in one transaction.
/// </summary>
/// <param name="prepared">The migrations, prepared for the database that recorded them.</param>
/// <param name="dataSource">The way to it.</param>
/// <param name="historySchema">The schema of the history; the default one when not given.</param>
/// <param name="emptyDatabase">
/// Where the files are run to be compared; null for a kind of database that runs what is written.
/// </param>
internal sealed class ConvertedMigrationRecorder(
    PreparedDirectory prepared,
    IDataSource dataSource,
    HistorySchema? historySchema = null,
    EmptyDatabase? emptyDatabase = null
)
{
    private readonly HistorySchema _historySchema = historySchema ?? HistorySchema.Default;
    private readonly IMigrationDatabase _database = prepared.Database;
    private readonly ReadableDirectory _directory = prepared.Directory;

    /// <summary>
    /// Writes the new hash of every applied migration whose file has another one, when the SQL that its history keeps
    /// is the SQL of the file: all of them in one transaction, or none.
    /// </summary>
    /// <param name="accepted">
    /// The numbers, names or labels of the migrations recorded without SQL, which is nothing to compare, that are taken
    /// as they are.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<RecordingReport> MarkConvertedAsync(
        IReadOnlyList<string> accepted,
        CancellationToken cancellationToken = default
    )
    {
        await using var held = await _database
            .LockAsync(dataSource, cancellationToken)
            .ConfigureAwait(false);

        var history = _database.HistoryOf(held.Session, _historySchema);

        var reading = await history
            .ReadAsync(held.Session, cancellationToken)
            .ConfigureAwait(false);

        if (reading.Refusal is not null)
        {
            return new RecordingReport([], reading.Refusal);
        }

        var records = reading.Records;

        // Without this, a wrong schema or connection would read as a database that has nothing left to convert.
        if (records.Count == 0)
        {
            var found = reading.IsThere
                ? "the history there has no migration"
                : "there is no migration history there";

            return RecordingReport.Refused(
                $"Nothing was recorded: {found}. Look at the connection and at '--history-schema'."
            );
        }

        var withoutFile = WithoutFile(records);

        if (withoutFile is not null)
        {
            return new RecordingReport([], withoutFile);
        }

        var files = _directory.Files.ToDictionary(x => x.FileName.Name);
        var recorded = records.Select(x => files[x.Name]).ToList();

        if (prepared.RefusalOfRecording(recorded, _historySchema) is { } barred)
        {
            return new RecordingReport([], barred);
        }

        var changed = records.Where(x => files[x.Name].Hash != x.Hash).ToList();
        var taken = accepted.Select(x => (Said: x, _directory.FileOf(x)?.FileName.Name)).ToList();

        var needless = taken.FirstOrDefault(x =>
            !changed.Any(y => y.Name == x.Name && y.IsWithoutSql)
        );

        if (needless.Said is not null)
        {
            return RecordingReport.Refused(
                $"'{needless.Said}' is not an applied migration that was changed and is recorded without SQL, which "
                    + "is what --accept takes. Nothing was recorded."
            );
        }

        if (changed.Count == 0)
        {
            return new RecordingReport([], null)
            {
                Notes = ["Every applied migration has the content it was applied with."],
            };
        }

        var plan = prepared.PendingAfter(records);

        if (plan.Refusal is not null)
        {
            return new RecordingReport([], plan.Refusal);
        }

        var ordered = prepared.Replay([.. recorded, .. _directory.Files.Except(recorded)]);

        var refusal = await new ConvertedSqlProof(_database, emptyDatabase)
            .RefusalAsync(
                records,
                ordered.Migrations,
                changed,
                taken.Select(x => x.Name).ToHashSet(),
                cancellationToken
            )
            .ConfigureAwait(false);

        if (refusal is not null)
        {
            return new RecordingReport([], refusal);
        }

        var kept = await RehashAsync(held.Session, history, changed, files, cancellationToken)
            .ConfigureAwait(false);

        if (kept is not null)
        {
            return RecordingReport.Refused(
                $"Nothing was recorded: the database did not write the record of {kept}. Look for a trigger or a policy "
                    + "on the history."
            );
        }

        return new RecordingReport([.. changed.Select(x => files[x.Name].FileName.Label)], null)
        {
            Notes = ["Nothing ran, and nothing of the database was changed but the hashes."],
        };
    }

    private MigrationRefusal? WithoutFile(IReadOnlyList<HistoryRecord> records) =>
        HistoryAgreement
            .Disagreements(prepared.Sequence, records)
            .FirstOrDefault(x => x.Code == DiagnosticDescriptors.AppliedMigrationWithoutFile.Id);

    // The name of the record that was not written, for which none of them is; or null.
    private static async ValueTask<string?> RehashAsync(
        IDbSession session,
        IHistoryRecords history,
        IReadOnlyList<HistoryRecord> changed,
        Dictionary<MigrationName, ReadMigration> files,
        CancellationToken cancellationToken
    )
    {
        await session.BeginAsync(cancellationToken).ConfigureAwait(false);

        foreach (var record in changed)
        {
            var isWritten = await history
                .RehashAsync(session, record.Name.Value, files[record.Name].Hash, cancellationToken)
                .ConfigureAwait(false);

            if (!isWritten)
            {
                await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);

                return record.Name.Value;
            }
        }

        // A commit that has begun is not cancelled.
        await session.CommitAsync(CancellationToken.None).ConfigureAwait(false);

        return null;
    }
}
