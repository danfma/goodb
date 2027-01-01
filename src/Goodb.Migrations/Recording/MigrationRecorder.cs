using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Recording;

/// <summary>What was recorded, or forgotten, without running anything.</summary>
/// <param name="Migrations">The migrations, as their labels or names.</param>
/// <param name="Refusal">Why the history was not touched, or null.</param>
internal sealed record RecordingReport(IReadOnlyList<string> Migrations, MigrationRefusal? Refusal)
{
    /// <summary>What who asked has to know.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The texts in <see cref="Notes"/> that are not of Goodb, as the SQL of a migration.</summary>
    public IReadOnlyList<string> Cited { get; init; } = [];

    /// <summary>The history was not touched, for what a baseline or a mark is refused (<c>ORM250</c>).</summary>
    public static RecordingReport Refused(string why) =>
        new([], MigrationRefusal.Of(DiagnosticDescriptors.BaselineRefused, why));
}

/// <summary>
/// Writes to the history of a database what no run of a migration does: <c>baseline</c> and <c>mark</c> (031), but for
/// <c>mark --converted</c>, which is <see cref="ConvertedMigrationRecorder"/>. Each holds the lock of the database, and
/// writes in one transaction.
/// </summary>
/// <param name="prepared">The migrations, prepared for the database that records them.</param>
/// <param name="dataSource">The way to it.</param>
/// <param name="toolVersion">What the history says that recorded.</param>
/// <param name="historySchema">The schema of the history; the default one when not given.</param>
/// <param name="migrationsDirectory">The directory as it was named by who asked, or null for the default one.</param>
internal sealed class MigrationRecorder(
    PreparedDirectory prepared,
    IDataSource dataSource,
    string toolVersion,
    HistorySchema? historySchema = null,
    string? migrationsDirectory = null
)
{
    private readonly HistorySchema _historySchema = historySchema ?? HistorySchema.Default;
    private readonly IMigrationDatabase _database = prepared.Database;
    private readonly ReadableDirectory _directory = prepared.Directory;

    private readonly ScriptCommand _script = new(
        prepared.Database.Name,
        historySchema ?? HistorySchema.Default,
        migrationsDirectory
    );

    /// <summary>
    /// Records as applied the migrations up to <paramref name="through"/>, for a database that has their tables.
    /// </summary>
    /// <param name="through">The number of the last of them; the first migration when not given.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<RecordingReport> BaselineAsync(
        int? through = null,
        CancellationToken cancellationToken = default
    )
    {
        var last =
            through ?? (_directory.Files.Count > 0 ? _directory.Files[0].FileName.Number : null);

        if (last is null || _directory.Files.All(x => x.FileName.Number != last))
        {
            return RecordingReport.Refused(
                last is null ? "There is no migration." : $"There is no migration {last}."
            );
        }

        var recorded = _directory.Files.Where(x => x.FileName.Number <= last).ToList();

        if (prepared.RefusalOfRecording(recorded, _historySchema) is { } barred)
        {
            return new RecordingReport([], barred);
        }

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

        if (reading.Records.Count > 0)
        {
            return RecordingReport.Refused(
                $"{reading.Records[0].Name.Value} is already recorded: a baseline is for a database without history."
            );
        }

        var external = await ExternalTableCheck
            .RefusalAsync(
                _database.TablesOf(held.Session),
                prepared.Sequence.Externals.Before(LackedBeyond(recorded)).BeforeAll,
                cancellationToken
            )
            .ConfigureAwait(false);

        if (external is not null)
        {
            return new RecordingReport(
                [],
                external with
                {
                    Message = external.Message + "\nNothing was recorded.",
                }
            );
        }

        var findings = await LookForAsync(held.Session, recorded, cancellationToken)
            .ConfigureAwait(false);

        if (findings.Missing.Count > 0)
        {
            return RecordingReport.Refused(
                "Nothing was recorded, because the database does not have:\n  "
                    + string.Join("\n  ", findings.Missing)
            );
        }

        var review = await SchemaReview
            .OfAsync(
                held.Session,
                prepared,
                [.. recorded.Select(x => x.FileName.Name)],
                _script,
                cancellationToken,
                compareIndexConditions: true
            )
            .ConfigureAwait(false);

        await RecordAsync(held.Session, history, recorded, RecordedBy.Baseline, cancellationToken)
            .ConfigureAwait(false);

        var notRun = recorded
            .Where(x => x.File.Statements.Any(s => s is SqlBlock or Declare))
            .Select(x => $"The 'sql' of {x.FileName.Label} did not run.")
            .Concat(
                recorded
                    .Where(x => x.File.Statements.Any(s => s is DataStatement))
                    .Select(x => $"The data statements of {x.FileName.Label} did not run.")
            );

        return new RecordingReport([.. recorded.Select(x => x.FileName.Label)], null)
        {
            Notes = [.. findings.Notes, .. review.Notes, .. notRun],
        };
    }

    /// <summary>Records one migration as applied, without running it and without looking at the database.</summary>
    /// <param name="migration">Its number, name or label.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<RecordingReport> MarkAppliedAsync(
        string migration,
        CancellationToken cancellationToken = default
    )
    {
        var found = _directory.FileOf(migration);

        if (found is null)
        {
            return RecordingReport.Refused($"There is no migration '{migration}'.");
        }

        if (prepared.RefusalOfRecording([found], _historySchema) is { } barred)
        {
            return new RecordingReport([], barred);
        }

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

        if (reading.Records.Any(x => x.Name == found.FileName.Name))
        {
            return RecordingReport.Refused($"{found.FileName.Name.Value} is already recorded.");
        }

        if (ProblemOfRecording(found, reading.Records) is { } problem)
        {
            return RecordingReport.Refused(
                $"{found.FileName.Label} cannot come next in this history: {problem}. {Remedy(found, reading.Records)}"
            );
        }

        await RecordAsync(held.Session, history, [found], RecordedBy.Marked, cancellationToken)
            .ConfigureAwait(false);

        return new RecordingReport([found.FileName.Label], null)
        {
            Notes = ["Nothing ran, and nothing of the database was verified."],
        };
    }

    /// <summary>
    /// Removes the record of one migration, whether or not it has its file. It is refused when the history that is left
    /// does not replay; the last record, and one without its file, can always go.
    /// </summary>
    /// <param name="migration">Its number, name or label; the name alone when no file has it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<RecordingReport> ForgetAsync(
        string migration,
        CancellationToken cancellationToken = default
    )
    {
        var file = _directory.FileOf(migration);
        var name = file?.FileName.Name.Value ?? migration;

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

        // A record without its file takes nothing away from the replay.
        if (
            file is not null
            && ProblemOfForgetting(file.FileName.Name, reading.Records) is { } problem
        )
        {
            return RecordingReport.Refused(problem);
        }

        var isForgotten =
            reading.IsThere
            && await history
                .ForgetAsync(held.Session, name, cancellationToken)
                .ConfigureAwait(false);

        return isForgotten
            ? new RecordingReport([name], null)
            {
                Notes = ["Nothing of the database was changed but its history."],
            }
            : RecordingReport.Refused($"{name} is not recorded.");
    }

    // An order that 'apply' would refuse is not recorded. A history with a name that no file has is for 'apply' to refuse.
    private string? ProblemOfRecording(
        ReadMigration migration,
        IReadOnlyList<HistoryRecord> records
    )
    {
        var names = records.Select(x => x.Name).Append(migration.FileName.Name).ToList();

        return names.All(IsOfAFile) ? DatabaseOrder.ProblemAfter(prepared, names) : null;
    }

    // A record is not forgotten when the history left would not replay. The last one has none after it, so every
    // history can be taken back to its start.
    private string? ProblemOfForgetting(MigrationName name, IReadOnlyList<HistoryRecord> records)
    {
        var later = records.SkipWhile(x => x.Name != name).Skip(1).ToList();

        if (later.Count == 0)
        {
            return null;
        }

        var kept = records.Select(x => x.Name).Where(x => x != name && IsOfAFile(x));

        if (DatabaseOrder.ProblemAfter(prepared, kept) is not { } problem)
        {
            return null;
        }

        var fromTheLast = string.Join(", ", later.Select(x => x.Name.Value).Reverse());

        return $"{name.Value} is not forgotten: in the history that would be left, {problem}. To record them again, "
            + $"when the database has what {name.Value} does: forget first ('goodb migration mark <name> --forget'), "
            + $"from the last one back: {fromTheLast}; then {name.Value}. Then mark applied ('goodb migration mark "
            + "<name> --applied'), in the order they were recorded, those that the database has, and run no 'apply' "
            + $"until then.{AdviceOnMissingFiles(later)}";
    }

    private string AdviceOnMissingFiles(IReadOnlyList<HistoryRecord> records)
    {
        var names = records.Where(x => !IsOfAFile(x.Name)).Select(x => x.Name.Value).ToList();

        return names.Count == 0
            ? string.Empty
            : $" Before that, restore the files of {string.Join(", ", names)}, from version control: without them these "
                + "cannot be marked again.";
    }

    private bool IsOfAFile(MigrationName name) =>
        _directory.Files.Any(x => x.FileName.Name == name);

    // What to do about the migrations before it that are not recorded, and about those that are.
    private string Remedy(ReadMigration migration, IReadOnlyList<HistoryRecord> records)
    {
        const string forget =
            "If one that is recorded needs it, forget that one, and mark it again after it.";

        var scripts = ScriptsOfMissing(migration, records);

        return scripts.Count == 0
            ? forget
            : "If this database already has what the migrations it needs do, mark those first; if not, run the SQL "
                + $"that {string.Join(" and ", scripts)} gives, with the other tool. {forget}";
    }

    // A script for each run of migrations before this one that the history lacks: a block of one that is recorded
    // would stop the script.
    private List<string> ScriptsOfMissing(
        ReadMigration migration,
        IReadOnlyList<HistoryRecord> records
    )
    {
        var recorded = records.Select(x => x.Name).ToHashSet();
        var earlier = _directory.Files.Where(x => x.FileName.Number < migration.FileName.Number);
        var runs = new List<List<ReadMigration>>();
        var isRunOpen = false;

        foreach (var file in earlier)
        {
            if (recorded.Contains(file.FileName.Name))
            {
                isRunOpen = false;

                continue;
            }

            if (!isRunOpen)
            {
                runs.Add([]);
                isRunOpen = true;
            }

            runs[^1].Add(file);
        }

        return [.. runs.Select(ScriptOf)];
    }

    private string ScriptOf(IReadOnlyList<ReadMigration> run)
    {
        var names = run.Select(x => x.FileName.Name).ToHashSet();

        var drops = prepared
            .Sequence.Migrations.Where(x => names.Contains(x.File.Name))
            .Any(x => x.Drops.Count > 0);

        return $"'{_script.For(run[0].FileName.Number, run[^1].FileName.Number, drops)}'";
    }

    // What a baseline leaves to 'apply'.
    private List<PreparedMigration> LackedBeyond(IReadOnlyList<ReadMigration> recorded)
    {
        var names = recorded.Select(x => x.FileName.Name).ToHashSet();

        return [.. prepared.Sequence.Migrations.Where(x => !names.Contains(x.File.Name))];
    }

    // The tables of the schema that the migrations up to the last of them give.
    private async ValueTask<TableFindings> LookForAsync(
        IDbSession session,
        IReadOnlyList<ReadMigration> recorded,
        CancellationToken cancellationToken
    )
    {
        var state = _directory.Replay(recorded).Final;
        var catalog = _database.TablesOf(session);
        var views = _database.ViewsOf(session);
        var live = state.Identities.Select(x => x.Id).ToHashSet();

        var kept = state
            .Columns.SelectMany(x => x.Parts, (column, part) => (Column: column, part.Column))
            .ToLookup(x => $"{x.Column.Module}.{x.Column.Entity}", x => x.Item2);

        var missing = new List<string>();
        var notes = new List<string>();

        foreach (
            var table in PhysicalLowering.TablesOf(state, [], _directory.Convention, earlier: [])
        )
        {
            var findings = await catalog
                .LookForAsync(
                    table,
                    live.Contains(table.EntityId),
                    kept[table.Declared.Entity!].ToHashSet(),
                    cancellationToken
                )
                .ConfigureAwait(false);

            missing.AddRange(findings.Missing);
            notes.AddRange(findings.Notes);
        }

        foreach (var view in ReplayedViewRules.ViewsOf(state, _directory.Convention))
        {
            var found = await views
                .LookForAsync(view, comparesQueries: false, cancellationToken)
                .ConfigureAwait(false);

            if (!found.IsThere)
            {
                missing.Add($"view {found.Name}");
            }
        }

        return new TableFindings(missing, notes);
    }

    private async ValueTask RecordAsync(
        IDbSession session,
        IHistoryRecords history,
        IReadOnlyList<ReadMigration> migrations,
        RecordedBy how,
        CancellationToken cancellationToken
    )
    {
        var byName = prepared.Sequence.Migrations.ToDictionary(x => x.File.Name);

        await session.BeginAsync(cancellationToken).ConfigureAwait(false);
        await history.CreateIfMissingAsync(session, cancellationToken).ConfigureAwait(false);

        foreach (var migration in migrations)
        {
            await history
                .RecordAsync(
                    session,
                    byName[migration.FileName.Name],
                    how,
                    toolVersion,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }

        // A commit that has begun is not cancelled.
        await session.CommitAsync(CancellationToken.None).ConfigureAwait(false);
    }
}
