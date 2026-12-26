using System.Data.Common;
using Goodb.Abstractions.Providers;

namespace Goodb.Migrations.Applying;

/// <summary>What the history said of a migration whose commit was not answered, and how the run goes on.</summary>
/// <param name="IsApplied">Whether the record of the migration is there.</param>
/// <param name="Refusal">Why the run ends here, or null.</param>
internal sealed record Settlement(bool IsApplied, MigrationRefusal? Refusal);

/// <summary>
/// A commit, or a record without a transaction, that the server did not answer: only the history, asked on another
/// connection, can say what became of it. The session of the lock is lost with the answer.
/// </summary>
internal sealed class UnansweredCommit(
    IDataSource dataSource,
    IRunLock held,
    IHistoryRecords history
)
{
    /// <param name="migration">The migration whose answer was lost.</param>
    /// <param name="unanswered">What the client got instead.</param>
    /// <param name="applied">The migrations applied before it, in this run.</param>
    /// <param name="isLast">Whether none is pending after it.</param>
    public async ValueTask<Settlement> SettleAsync(
        PreparedMigration migration,
        Unanswered unanswered,
        IReadOnlyList<string> applied,
        bool isLast
    )
    {
        // The connection is given back first: the pool may have no other.
        await held.DisposeAsync().ConfigureAwait(false);

        var isRecorded = await IsRecordedAsync(migration).ConfigureAwait(false);

        if (isRecorded != true)
        {
            var notKnown = MigrationRefusal.NotKnown(
                migration,
                unanswered,
                wasRead: isRecorded is not null,
                applied
            );

            return new Settlement(IsApplied: false, notKnown);
        }

        // Without the session of the lock the run ends here.
        var rest = isLast
            ? null
            : MigrationRefusal.AppliedUnanswered(migration, unanswered.Failure);

        return new Settlement(IsApplied: true, rest);
    }

    // With a new connection, and not with the token of the call: the run is over, and this says how it ended.
    // Null when the history cannot be read, which says nothing of the record.
    private async ValueTask<bool?> IsRecordedAsync(PreparedMigration migration)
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
}
