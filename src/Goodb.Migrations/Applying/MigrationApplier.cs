using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Applying;

/// <summary>What an apply did.</summary>
/// <param name="Applied">The migrations it applied, in order.</param>
/// <param name="Refusal">Why it stopped before the last one, or null.</param>
internal sealed record ApplyReport(IReadOnlyList<string> Applied, MigrationRefusal? Refusal);

/// <summary>
/// Applies to a PostgreSQL database the migrations that its history does not have, in order, each in a transaction
/// with its record (031, piece G). All of them run on the session that holds the lock of the database, which is made
/// clean before each.
/// </summary>
internal sealed class MigrationApplier(
    IDataSource dataSource,
    string toolVersion,
    HistorySchema? historySchema = null
)
{
    private const string ReadStringsAsStandard = "standard_conforming_strings = on";

    private const string LockGivenUp =
        "The run no longer holds the lock of the database: a migration before it gave it up, as with "
        + "pg_advisory_unlock_all(). Run apply again.";

    /// <param name="sequence">Every migration of the directory.</param>
    /// <param name="allowDestructive">Whether a migration that drops something may run.</param>
    /// <param name="onApplied">Told each migration once it is committed, so that it is known when a later one throws.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<ApplyReport> ApplyAsync(
        MigrationSequence sequence,
        bool allowDestructive = false,
        Action<string>? onApplied = null,
        CancellationToken cancellationToken = default
    )
    {
        var schema = historySchema ?? HistorySchema.Default;
        var applied = new List<string>();
        var clash = MigrationRefusal.InTheSchemaOfTheHistory(sequence.Migrations, schema);

        if (clash is not null)
        {
            return new ApplyReport(applied, clash);
        }

        await using var held = await DatabaseLock
            .TakeAsync(dataSource, cancellationToken)
            .ConfigureAwait(false);

        var history = HistoryTable.Of(held.Session, schema);

        var reading = await history
            .ReadAsync(held.Session, cancellationToken)
            .ConfigureAwait(false);

        var refusal = reading.Refusal ?? Disagreement(sequence, reading.Records);

        if (refusal is not null)
        {
            return new ApplyReport(applied, refusal);
        }

        var recorded = reading.Records.Select(x => x.Name).ToHashSet();

        foreach (var migration in sequence.Migrations)
        {
            if (recorded.Contains(migration.File.Name))
            {
                continue;
            }

            if (migration.Drops.Count > 0 && !allowDestructive)
            {
                return new ApplyReport(applied, MigrationRefusal.Destructive(migration));
            }

            var failure =
                await PrepareAsync(held, migration, applied, cancellationToken)
                    .ConfigureAwait(false)
                ?? (
                    migration.RunsInTransaction
                        ? await RunWholeAsync(
                                held.Session,
                                history,
                                migration,
                                applied,
                                cancellationToken
                            )
                            .ConfigureAwait(false)
                        : await RunOneByOneAsync(
                                held,
                                history,
                                migration,
                                applied,
                                cancellationToken
                            )
                            .ConfigureAwait(false)
                );

            if (failure is not null)
            {
                return new ApplyReport(applied, failure);
            }

            applied.Add(migration.File.Label);
            onApplied?.Invoke(migration.File.Label);
        }

        return new ApplyReport(applied, null);
    }

    // A clean session, and the lock still on it.
    private static async ValueTask<MigrationRefusal?> PrepareAsync(
        DatabaseLock held,
        PreparedMigration migration,
        IReadOnlyList<string> applied,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await held.ResetAsync(cancellationToken).ConfigureAwait(false);

            return await held.IsHeldAsync(cancellationToken).ConfigureAwait(false)
                ? null
                : MigrationRefusal.NotApplied(migration, LockGivenUp, applied);
        }
        catch (DbException failure)
        {
            return MigrationRefusal.Failed(migration, null, failure, [], applied);
        }
    }

    // The record goes first: whoever records the same migration meanwhile, as a script, fails before it changes
    // anything.
    private async ValueTask<MigrationRefusal?> RunWholeAsync(
        IDbSession session,
        HistoryTable history,
        PreparedMigration migration,
        IReadOnlyList<string> applied,
        CancellationToken cancellationToken
    )
    {
        var running = default(ChangeSql);
        await session.BeginAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await ExecuteAsync(session, "SET LOCAL " + ReadStringsAsStandard, cancellationToken)
                .ConfigureAwait(false);

            await history.CreateIfMissingAsync(session, cancellationToken).ConfigureAwait(false);

            await history
                .RecordAsync(session, migration, RecordedBy.Apply, toolVersion, cancellationToken)
                .ConfigureAwait(false);

            foreach (var statement in migration.Statements)
            {
                running = statement;

                await ExecuteAsync(session, statement, cancellationToken).ConfigureAwait(false);
            }

            running = null;
            await session.CommitAsync(cancellationToken).ConfigureAwait(false);

            return null;
        }
        catch (DbException failure)
        {
            await UndoAsync(session).ConfigureAwait(false);

            return MigrationRefusal.Failed(migration, running, failure, [], applied);
        }
        catch
        {
            await UndoAsync(session).ConfigureAwait(false);
            throw;
        }
    }

    private async ValueTask<MigrationRefusal?> RunOneByOneAsync(
        DatabaseLock held,
        HistoryTable history,
        PreparedMigration migration,
        IReadOnlyList<string> applied,
        CancellationToken cancellationToken
    )
    {
        var session = held.Session;
        var ran = new List<ChangeSql>();
        var running = default(ChangeSql);

        try
        {
            await ExecuteAsync(session, "SET " + ReadStringsAsStandard, cancellationToken)
                .ConfigureAwait(false);

            await history.CreateIfMissingAsync(session, cancellationToken).ConfigureAwait(false);

            foreach (var statement in migration.Statements)
            {
                running = statement;

                await ExecuteAsync(session, statement, cancellationToken).ConfigureAwait(false);
                ran.Add(statement);
            }

            running = null;

            // The record is written by who began the run, whatever the file set in the session.
            await held.ResetAsync(cancellationToken).ConfigureAwait(false);

            await history
                .RecordAsync(session, migration, RecordedBy.Apply, toolVersion, cancellationToken)
                .ConfigureAwait(false);

            return null;
        }
        catch (DbException failure)
        {
            return MigrationRefusal.Failed(migration, running, failure, ran, applied);
        }
    }

    // An applied migration has to have its file, with the content it was applied with.
    private static MigrationRefusal? Disagreement(
        MigrationSequence sequence,
        IReadOnlyList<HistoryRecord> records
    )
    {
        var byName = sequence.Migrations.ToDictionary(x => x.File.Name);

        foreach (var record in records)
        {
            if (!byName.TryGetValue(record.Name, out var migration))
            {
                return MigrationRefusal.Of(
                    DiagnosticDescriptors.AppliedMigrationWithoutFile,
                    record.Name,
                    WhereItWent(sequence, records, record)
                );
            }

            if (migration.Hash != record.Hash)
            {
                return MigrationRefusal.Of(
                    DiagnosticDescriptors.AppliedMigrationChanged,
                    record.Name
                );
            }
        }

        return null;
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
                + $"--forget' and 'goodb migration mark {renamed.File.Name.Value} --applied'";
    }

    private static async ValueTask ExecuteAsync(
        IDbSession session,
        string sql,
        CancellationToken cancellationToken
    ) =>
        await session
            .ExecuteAsync(new PreparedStatement(sql), cancellationToken)
            .ConfigureAwait(false);

    private static async ValueTask ExecuteAsync(
        IDbSession session,
        ChangeSql statement,
        CancellationToken cancellationToken
    ) =>
        await session
            .ExecuteAsync(VerbatimStatement.Of(statement.Sql), cancellationToken)
            .ConfigureAwait(false);

    // Not with the token of the call, which may be what stopped it. A rollback that cannot be run, as on a broken
    // connection, is done by the server, and must not take the place of what failed.
    private static async ValueTask UndoAsync(IDbSession session)
    {
        try
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            // The transaction ends with the connection.
        }
    }
}
