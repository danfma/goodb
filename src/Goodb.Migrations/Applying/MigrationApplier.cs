using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>What an apply did.</summary>
/// <param name="Applied">The migrations it applied, in order.</param>
/// <param name="Refusal">Why it stopped before the last one, or null.</param>
internal sealed record ApplyReport(IReadOnlyList<string> Applied, MigrationRefusal? Refusal)
{
    /// <summary>The rows of the data statements of the migrations it applied, in the order they ran.</summary>
    public IReadOnlyList<AffectedRows> Rows { get; init; } = [];

    /// <summary>What who asked has to know of the database as it is now, whether or not something was applied.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>
/// Applies to a database the migrations that its history does not have, in order, each in a transaction
/// with its record (031, piece G). All of them run on the session that holds the lock of the database, which is made
/// clean before each.
/// </summary>
internal sealed class MigrationApplier(
    IDataSource dataSource,
    string toolVersion,
    HistorySchema? historySchema = null,
    string? migrationsDirectory = null
)
{
    private readonly HistorySchema _historySchema = historySchema ?? HistorySchema.Default;

    /// <param name="source">The migrations of the directory, prepared for the database that they are applied to.</param>
    /// <param name="allowDestructive">Whether a migration that drops something may run.</param>
    /// <param name="onApplied">
    /// Told each migration once it is committed, with the rows of its data statements, so that it is known when a later
    /// one throws.
    /// </param>
    /// <param name="onWarning">
    /// Told each warning before the first migration runs, for the same reason; and one of an adopted index before its
    /// migration runs.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="MigrationCanceledException">Cancelled in a migration without a transaction.</exception>
    public async ValueTask<ApplyReport> ApplyAsync(
        IMigrationSource source,
        bool allowDestructive = false,
        Action<string, IReadOnlyList<AffectedRows>>? onApplied = null,
        Action<string>? onWarning = null,
        CancellationToken cancellationToken = default
    )
    {
        var report = await RunAsync(
                source,
                allowDestructive,
                onApplied,
                onWarning,
                cancellationToken
            )
            .ConfigureAwait(false);

        // What ran before a refusal stays, and so does what it left without its policy, index, constraint or foreign key.
        return report.Refusal is null || report.Applied.Count > 0
            ? report with
            {
                Notes = await SchemaNotesAsync(source, cancellationToken).ConfigureAwait(false),
            }
            : report;
    }

    // On a session of its own: the one of the lock was given back.
    private async ValueTask<IReadOnlyList<string>> SchemaNotesAsync(
        IMigrationSource source,
        CancellationToken cancellationToken
    )
    {
        if (!SchemaReview.IsAskedOf(source))
        {
            return [];
        }

        var database = source.Sequence.Database;

        try
        {
            await using var session = await dataSource
                .OpenAsync(cancellationToken)
                .ConfigureAwait(false);

            var reading = await database
                .HistoryOf(session, _historySchema)
                .ReadAsync(session, cancellationToken)
                .ConfigureAwait(false);

            IReadOnlyList<MigrationName> applied = [.. reading.Records.Select(x => x.Name)];

            var review = await SchemaReview
                .OfAsync(
                    session,
                    source,
                    applied,
                    new ScriptCommand(database.Name, _historySchema, migrationsDirectory),
                    cancellationToken
                )
                .ConfigureAwait(false);

            return review.Notes;
        }
        catch (Exception failure) when (failure is DbException or OperationCanceledException)
        {
            // What was applied is committed, whatever keeps the database from answering now.
            return
            [
                $"The database could not be asked whether its tables have their tables, columns, policies, indexes and foreign keys, or other constraints: {failure.Message} "
                    + "'goodb migration status' asks again.",
            ];
        }
    }

    private async ValueTask<ApplyReport> RunAsync(
        IMigrationSource source,
        bool allowDestructive,
        Action<string, IReadOnlyList<AffectedRows>>? onApplied,
        Action<string>? onWarning,
        CancellationToken cancellationToken
    )
    {
        var sequence = source.Sequence;
        var database = sequence.Database;
        var applied = new List<string>();
        var rows = new List<AffectedRows>();
        var clash = _historySchema.RefusalOf(sequence.Migrations);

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

        var refusal =
            reading.Refusal
            ?? HistoryAgreement.Disagreements(sequence, reading.Records).FirstOrDefault();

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

        foreach (var warning in plan.Warnings.Concat(pending.SelectMany(x => x.Notes)))
        {
            onWarning?.Invoke(warning);
        }

        var externals = sequence.Externals.Before(pending);

        var lacking =
            UnnamedCallOf(pending)
            ?? await LackingAsync(
                    database,
                    held.Session,
                    pending,
                    externals.BeforeAll,
                    cancellationToken
                )
                .ConfigureAwait(false);

        if (lacking is not null)
        {
            return new ApplyReport(applied, lacking);
        }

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
                return new ApplyReport(applied, barred) { Rows = rows };
            }

            var otherExternal = await ExternalTableCheck
                .RefusalBeforeAsync(
                    held,
                    database.TablesOf(held.Session),
                    migration,
                    externals.PutOffTo(migration.File.Name),
                    applied,
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (otherExternal is not null)
            {
                return new ApplyReport(applied, otherExternal) { Rows = rows };
            }

            var otherColumn = await AdoptedColumnCheck
                .RefusalAsync(
                    held,
                    database.TablesOf(held.Session),
                    migration,
                    applied,
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (otherColumn is not null)
            {
                return new ApplyReport(applied, otherColumn) { Rows = rows };
            }

            var adopted = await AdoptedIndexCheck
                .LookForAsync(
                    held,
                    database.IndexesOf(held.Session),
                    migration,
                    applied,
                    cancellationToken
                )
                .ConfigureAwait(false);

            foreach (var warning in adopted.Warnings)
            {
                onWarning?.Invoke(warning);
            }

            if (adopted.Refusal is not null)
            {
                return new ApplyReport(applied, adopted.Refusal) { Rows = rows };
            }

            var otherView = await AdoptedViewCheck
                .RefusalAsync(
                    held,
                    database.ViewsOf(held.Session),
                    migration,
                    applied,
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (otherView is not null)
            {
                return new ApplyReport(applied, otherView) { Rows = rows };
            }

            var run = new MigrationRun(
                held,
                history,
                database.ExecutionOfAMigration(migration),
                migration,
                applied,
                toolVersion
            );

            var outcome = await run.RunAsync(cancellationToken).ConfigureAwait(false);

            if (outcome.Refusal is not null)
            {
                return new ApplyReport(applied, outcome.Refusal) { Rows = rows };
            }

            var settlement = await SettleAsync(
                    outcome,
                    held,
                    history,
                    migration,
                    applied,
                    isLast: migration == pending[^1]
                )
                .ConfigureAwait(false);

            if (settlement is { IsApplied: false })
            {
                return new ApplyReport(applied, settlement.Refusal) { Rows = rows };
            }

            applied.Add(migration.File.Label);
            rows.AddRange(outcome.Rows);
            onApplied?.Invoke(migration.File.Label, outcome.Rows);

            if (settlement?.Refusal is { } rest)
            {
                return new ApplyReport(applied, rest) { Rows = rows };
            }
        }

        return new ApplyReport(applied, null) { Rows = rows };
    }

    // What became of a migration whose commit was not answered, for which the lock is given up first; null when it was
    // answered.
    private async ValueTask<Settlement?> SettleAsync(
        RunOutcome outcome,
        IRunLock held,
        IHistoryRecords history,
        PreparedMigration migration,
        IReadOnlyList<string> applied,
        bool isLast
    )
    {
        if (outcome.Lost is not { } unanswered)
        {
            return null;
        }

        // The connection of the lock is given back first: the pool may have no other.
        await held.DisposeAsync().ConfigureAwait(false);

        return await new UnansweredCommit(dataSource, history)
            .SettleAsync(migration, unanswered, applied, isLast)
            .ConfigureAwait(false);
    }

    // What the database lacks for the pending migrations, asked before the first of them runs (043, 049).
    private static async ValueTask<MigrationRefusal?> LackingAsync(
        IMigrationDatabase database,
        IDbSession session,
        IReadOnlyList<PreparedMigration> pending,
        IReadOnlyList<AskedExternal> externals,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var external = await ExternalTableCheck
                .RefusalAsync(database.TablesOf(session), externals, cancellationToken)
                .ConfigureAwait(false);

            if (external is not null)
            {
                return external with { Message = external.Message + "\nNothing was applied." };
            }

            return pending.Count == 0
                ? null
                : await database
                    .RefusalBeforeAsync(session, pending, cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            var problem =
                $"The database could not be asked about what the migrations need: {failure.Message}";

            // With nothing pending, the external tables alone were asked for.
            return pending.Count == 0
                ? MigrationRefusal.Of(DiagnosticDescriptors.ExternalTableDiffers, problem)
                : MigrationRefusal.NotApplied(pending[0], problem, []);
        }
    }

    // A call with no name for the database keeps every pending migration from running (042).
    private static MigrationRefusal? UnnamedCallOf(IReadOnlyList<PreparedMigration> pending) =>
        pending.Select(x => x.UnnamedCall).FirstOrDefault(x => x is not null) is { } unnamed
            ? unnamed with
            {
                Message = unnamed.Message + "\nNothing was applied.",
            }
            : null;
}
